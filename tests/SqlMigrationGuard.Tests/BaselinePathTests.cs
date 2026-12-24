using System.Diagnostics;
using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Configuration;

namespace SqlMigrationGuard.Tests;

/// <summary>
/// A baseline has to match the same finding however the scan was started: from the repository root, from the
/// migrations folder, with a relative or a full path, or with --diff-base.
/// </summary>
public sealed class BaselinePathTests : IDisposable
{
    // Relative on purpose: "sqlguard scan ." and "sqlguard scan ./Migrations" pass relative paths.
    // Kept in the temp folder, because files under "bin" are never scanned.
    private readonly string _repo = Path.GetRelativePath(
        Directory.GetCurrentDirectory(),
        Path.Combine(Path.GetTempPath(), "sqlguard-baseline-paths-" + Guid.NewGuid().ToString("N")));

    private readonly MigrationAnalyzer _analyzer = new();

    public BaselinePathTests() => Write("Migrations/001_Old.sql", "DROP TABLE dbo.OldTable;");

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Baseline_MatchesRelativeAndFullPaths(bool baselineWithFullPath, bool scanWithFullPath)
    {
        SaveBaseline(baselineWithFullPath ? Path.GetFullPath(_repo) : _repo);

        var root = scanWithFullPath ? Path.GetFullPath(_repo) : _repo;

        Assert.Empty(_analyzer.AnalyzePath(root).Findings);
        Assert.Empty(_analyzer.AnalyzePath(Path.Combine(root, "Migrations")).Findings);
    }

    [Fact]
    public void Baseline_IsUsedWhenComparingWithAGitRef()
    {
        Git("init", "-q");
        Write("Migrations/001_Old.sql", "SELECT 1;");
        Git("add", "-A");
        Git("-c", "user.name=t", "-c", "user.email=t@example.invalid", "-c", "commit.gpgsign=false", "commit", "-qm", "first");

        Write("Migrations/001_Old.sql", "DROP TABLE dbo.OldTable;");
        Assert.Single(_analyzer.AnalyzeGitDiff(_repo, "HEAD").Findings);

        SaveBaseline(_repo);

        var report = _analyzer.AnalyzeGitDiff(_repo, "HEAD");
        Assert.Empty(report.Findings);
        Assert.Equal(1, report.SuppressedByBaselineCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BaselineFileFromAnOlderVersion_StillWorks(bool scanWithFullPath)
    {
        // Written by 4.1.0 with "sqlguard baseline .": only the file name was stored.
        File.WriteAllText(Path.Combine(_repo, BaselineStore.DefaultFileName), """
            {
              "version": 1,
              "entries": [
                {
                  "fingerprint": "FINGERPRINT",
                  "ruleId": "SMG001",
                  "relativePath": "001_Old.sql",
                  "codeSnippet": "DROP TABLE dbo.OldTable;"
                }
              ]
            }
            """.Replace("FINGERPRINT", OldFingerprint("SMG001|001_old.sql|DROP TABLE dbo.OldTable;")));

        var report = _analyzer.AnalyzePath(scanWithFullPath ? Path.GetFullPath(_repo) : _repo);

        Assert.Empty(report.Findings);
        Assert.Equal(1, report.SuppressedByBaselineCount);
    }

    [Fact]
    public void Baseline_DoesNotHideTheSameFileNameInAnotherFolder()
    {
        SaveBaseline(_repo);
        Write("Reports/001_Old.sql", "DROP TABLE dbo.OldTable;");

        var finding = Assert.Single(_analyzer.AnalyzePath(_repo).Findings);

        Assert.Contains("Reports", finding.FilePath);
    }

    public void Dispose()
    {
        foreach (var file in Directory.GetFiles(_repo, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);

        Directory.Delete(_repo, recursive: true);
    }

    private static string OldFingerprint(string raw) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(raw)))[..16].ToLowerInvariant();

    private void SaveBaseline(string root)
    {
        var report = _analyzer.AnalyzePath(root, applyBaseline: false);
        Assert.Single(report.Findings);
        BaselineStore.CreateFromReport(report, root).SaveToFile(Path.Combine(_repo, BaselineStore.DefaultFileName));
    }

    private void Write(string path, string content)
    {
        var full = Path.Combine(_repo, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private void Git(params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = _repo, RedirectStandardError = true };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)!;
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
    }
}
