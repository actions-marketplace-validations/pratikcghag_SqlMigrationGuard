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

    public AnalysisReport AnalyzePath(string path)
    {
        if (File.Exists(path))
        {
            var kind = DetectKind(path, File.ReadAllText(path));
            if (kind is null)
                return new AnalysisReport([], []);

            var findings = AnalyzeContent(path, File.ReadAllText(path), kind.Value);
            return new AnalysisReport([path], findings);
        }

        if (!Directory.Exists(path))
            throw new DirectoryNotFoundException($"Path not found: {path}");

        var scannedFiles = new List<string>();
        var allFindings = new List<MigrationFinding>();

        foreach (var file in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories))
        {
            if (ShouldSkipPath(file))
                continue;

            var ext = Path.GetExtension(file);
            if (!ext.Equals(".cs", StringComparison.OrdinalIgnoreCase) && !ext.Equals(".sql", StringComparison.OrdinalIgnoreCase))
                continue;

            var content = File.ReadAllText(file);
            var kind = DetectKind(file, content);
            if (kind is null)
                continue;

            scannedFiles.Add(file);
            allFindings.AddRange(AnalyzeContent(file, content, kind.Value));
        }

        var ordered = allFindings
            .OrderByDescending(f => f.Severity)
            .ThenBy(f => f.FilePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.LineNumber)
            .ToList();

        return new AnalysisReport(scannedFiles, ordered);
    }

    public IReadOnlyList<MigrationFinding> AnalyzeContent(string fileName, string content, MigrationFileKind kind)
    {
        var findings = new List<MigrationFinding>();
        foreach (var rule in _rules)
        {
            findings.AddRange(rule.Evaluate(fileName, content, kind));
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
