using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Core.Configuration;

public sealed record BaselineEntry(
    string Fingerprint,
    string RuleId,
    string RelativePath,
    string CodeSnippet);

public sealed class BaselineDocument
{
    public int Version { get; set; } = 1;
    public List<BaselineEntry> Entries { get; set; } = [];
}

/// <summary>
/// Manages .sqlguard.baseline.json files for brownfield adoption on repositories with large
/// legacy migration histories. Existing historical hazards are fingerprinted by rule + relative file + snippet,
/// allowing Day-1 CI gates to pass while strictly blocking any newly introduced or modified hazards.
/// </summary>
public sealed class BaselineStore
{
    public const string DefaultFileName = ".sqlguard.baseline.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly HashSet<string> _fingerprints;
    public string BaseDirectory { get; }
    public IReadOnlyList<BaselineEntry> Entries { get; }

    public BaselineStore(string baseDirectory, IReadOnlyList<BaselineEntry> entries)
    {
        BaseDirectory = Path.GetFullPath(baseDirectory);
        Entries = entries;
        _fingerprints = new HashSet<string>(entries.Select(e => e.Fingerprint), StringComparer.OrdinalIgnoreCase);
    }

    public static BaselineStore CreateFromReport(AnalysisReport report, string baseDirectory)
    {
        var fullBase = File.Exists(baseDirectory)
            ? Path.GetDirectoryName(Path.GetFullPath(baseDirectory)) ?? Directory.GetCurrentDirectory()
            : Path.GetFullPath(baseDirectory);

        var entries = report.Findings
            .Select(f => CreateEntry(f, fullBase))
            .DistinctBy(e => e.Fingerprint, StringComparer.OrdinalIgnoreCase)
            .OrderBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.RuleId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new BaselineStore(fullBase, entries);
    }

    public static BaselineStore LoadFromFile(string baselineFilePath)
    {
        var fullPath = Path.GetFullPath(baselineFilePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"Baseline file not found: {baselineFilePath}", baselineFilePath);

        var baseDir = Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory();
        var json = File.ReadAllText(fullPath);
        var doc = JsonSerializer.Deserialize<BaselineDocument>(json, JsonOptions) ?? new BaselineDocument();
        return new BaselineStore(baseDir, doc.Entries);
    }

    public void SaveToFile(string baselineFilePath)
    {
        var doc = new BaselineDocument
        {
            Version = 1,
            Entries = [.. Entries]
        };

        var dir = Path.GetDirectoryName(Path.GetFullPath(baselineFilePath));
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        File.WriteAllText(baselineFilePath, JsonSerializer.Serialize(doc, JsonOptions) + Environment.NewLine);
    }

    public bool IsSuppressed(MigrationFinding finding)
    {
        // Up to 4.1.0, a scan started with a relative path stored only the file name. Those files still count.
        return _fingerprints.Contains(CreateEntry(finding, BaseDirectory).Fingerprint)
            || _fingerprints.Contains(CreateEntryForPath(finding, Path.GetFileName(finding.FilePath)).Fingerprint);
    }

    public AnalysisReport FilterReport(AnalysisReport report)
    {
        var active = new List<MigrationFinding>(report.Findings.Count);
        var suppressed = 0;

        foreach (var f in report.Findings)
        {
            if (IsSuppressed(f))
                suppressed++;
            else
                active.Add(f);
        }

        return new AnalysisReport(report.ScannedFiles, active, report.SuppressedByBaselineCount + suppressed);
    }

    public static BaselineEntry CreateEntry(MigrationFinding finding, string baseDirectory)
    {
        return CreateEntryForPath(finding, NormalizeRelativePath(finding.FilePath, baseDirectory));
    }

    private static BaselineEntry CreateEntryForPath(MigrationFinding finding, string relPath)
    {
        var snippet = (finding.CodeSnippet ?? string.Empty).Trim();
        var raw = $"{finding.RuleId.ToUpperInvariant()}|{relPath.ToLowerInvariant()}|{snippet}";
        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        var fingerprint = Convert.ToHexString(hashBytes)[..16].ToLowerInvariant();
        return new BaselineEntry(fingerprint, finding.RuleId.ToUpperInvariant(), relPath, snippet);
    }

    private static string NormalizeRelativePath(string filePath, string baseDirectory)
    {
        try
        {
            var rel = Path.GetRelativePath(baseDirectory, Path.GetFullPath(filePath)).Replace('\\', '/');
            if (!rel.StartsWith("../", StringComparison.Ordinal))
                return rel;
        }
        catch
        {
            // Fall through to filename fallback.
        }

        return Path.GetFileName(filePath).Replace('\\', '/');
    }
}
