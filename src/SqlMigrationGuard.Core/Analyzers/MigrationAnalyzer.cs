using SqlMigrationGuard.Core.Configuration;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Rules;

namespace SqlMigrationGuard.Core.Analyzers;

public sealed class MigrationAnalyzer
{
    private readonly IReadOnlyList<IMigrationRule> _rules;

    public MigrationAnalyzer(IReadOnlyList<IMigrationRule>? rules = null)
    {
        _rules = rules ?? RuleCatalog.All;
    }

    public AnalysisReport AnalyzePath(string path, SqlGuardConfig? config = null)
    {
        config ??= SqlGuardConfig.DiscoverOrDefault(path);

        if (File.Exists(path))
        {
            return AnalyzeFiles([path], config);
        }

        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Path not found: {path}");

        var candidateFiles = Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)
            .Where(f => !ShouldSkipPath(f))
            .Where(f =>
            {
                var ext = Path.GetExtension(f);
                return ext.Equals(".cs", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".sql", StringComparison.OrdinalIgnoreCase);
            });

        return AnalyzeFiles(candidateFiles, config);
    }

    public AnalysisReport AnalyzeGitDiff(string repoPath, string diffBase, SqlGuardConfig? config = null)
    {
        config ??= SqlGuardConfig.DiscoverOrDefault(repoPath);
        var changedFiles = GitDiffResolver.GetChangedMigrationFiles(repoPath, diffBase);
        return AnalyzeFiles(changedFiles, config);
    }

    public AnalysisReport AnalyzeFiles(IEnumerable<string> filePaths, SqlGuardConfig? config = null)
    {
        config ??= SqlGuardConfig.Default;
        var scannedFiles = new List<string>();
        var allFindings = new List<MigrationFinding>();

        foreach (var file in filePaths)
        {
            if (ShouldSkipPath(file) || config.IsPathExcluded(file) || !File.Exists(file))
                continue;

            var content = File.ReadAllText(file);
            var kind = DetectKind(file, content);
            if (kind is null)
                continue;

            scannedFiles.Add(file);
            allFindings.AddRange(AnalyzeContent(file, content, kind.Value, config));
        }

        var ordered = allFindings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.LineNumber)
            .ToList();

        return new AnalysisReport(scannedFiles, ordered);
    }

    public IReadOnlyList<MigrationFinding> AnalyzeContent(
        string fileName,
        string content,
        MigrationFileKind kind,
        SqlGuardConfig? config = null)
    {
        config ??= SqlGuardConfig.Default;
        var parsed = RuleCatalog.ParseForKind(content, kind);
        var findings = new List<MigrationFinding>();

        foreach (var rule in _rules)
        {
            if (config.IsRuleDisabled(rule.Metadata.Id))
                continue;

            if (config.Dialect != DatabaseDialect.All
                && rule.SupportedDialect != DatabaseDialect.All
                && rule.SupportedDialect != config.Dialect)
            {
                continue;
            }

            var effectiveSeverity = config.ResolveSeverity(rule.Metadata.Id, rule.Metadata.DefaultSeverity);
            foreach (var f in rule.Evaluate(fileName, content, kind, parsed))
            {
                findings.Add(f.Severity == effectiveSeverity ? f : f with { Severity = effectiveSeverity });
            }
        }

        return findings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.LineNumber)
            .ToList();
    }

    public static MigrationFileKind? DetectKind(string filePath, string content)
    {
        var ext = Path.GetExtension(filePath);
        if (ext.Equals(".sql", StringComparison.OrdinalIgnoreCase))
            return MigrationFileKind.TSqlScript;

        if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
        {
            if (filePath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)
                || filePath.EndsWith("ModelSnapshot.cs", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (content.Contains("MigrationBuilder", StringComparison.Ordinal))
                return MigrationFileKind.EfCoreMigration;
        }

        return null;
    }

    private static bool ShouldSkipPath(string filePath)
    {
        var normalized = filePath.Replace('\\', '/');
        return normalized.Contains("/bin/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/.git/", StringComparison.OrdinalIgnoreCase);
    }
}
