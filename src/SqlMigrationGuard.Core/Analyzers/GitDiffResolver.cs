using System.Diagnostics;

namespace SqlMigrationGuard.Core.Analyzers;

public static class GitDiffResolver
{
    /// <summary>
    /// Resolves newly added or modified .cs / .sql files compared against a git base ref (e.g. origin/main or HEAD~1).
    /// </summary>
    public static IReadOnlyList<string> GetChangedMigrationFiles(string repoPath, string diffBase)
    {
        var workingDir = File.Exists(repoPath)
            ? Path.GetDirectoryName(Path.GetFullPath(repoPath)) ?? Directory.GetCurrentDirectory()
            : Path.GetFullPath(repoPath);

        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("diff");
        psi.ArgumentList.Add("--name-only");
        psi.ArgumentList.Add("--diff-filter=AM");
        psi.ArgumentList.Add(diffBase);

        using var proc = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start git process for --diff-base.");

        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"git diff --diff-filter=AM {diffBase} failed (exit {proc.ExitCode}): {stderr.Trim()}");

        var gitRoot = GetGitRoot(workingDir) ?? workingDir;
        var results = new List<string>();

        foreach (var rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var rel = rawLine.Trim();
            if (!rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                && !rel.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var full = Path.GetFullPath(Path.Combine(gitRoot, rel));
            if (File.Exists(full))
            {
                results.Add(full);
            }
        }

        return results;
    }

    private static string? GetGitRoot(string workingDir)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("rev-parse");
        psi.ArgumentList.Add("--show-toplevel");

        using var proc = Process.Start(psi);
        if (proc is null) return null;
        var output = proc.StandardOutput.ReadToEnd().Trim();
        proc.WaitForExit();
        return proc.ExitCode == 0 && !string.IsNullOrWhiteSpace(output) ? output : null;
    }
}
