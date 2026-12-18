using System.Text.Json;
using System.Text.Json.Serialization;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Core.Configuration;

public enum DatabaseDialect
{
    All = 0,
    SqlServer = 1,
    PostgreSql = 2
}

public sealed class SqlGuardConfig
{
    public DatabaseDialect Dialect { get; set; } = DatabaseDialect.All;
    public List<string> ExcludePaths { get; set; } = [];
    public Dictionary<string, string> Rules { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static SqlGuardConfig Default { get; } = new();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static SqlGuardConfig LoadFromFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Config file not found: {filePath}", filePath);

        var json = File.ReadAllText(filePath);
        return JsonSerializer.Deserialize<SqlGuardConfig>(json, JsonOptions) ?? new SqlGuardConfig();
    }

    public static SqlGuardConfig DiscoverOrDefault(string targetPath, string? explicitConfigPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitConfigPath))
            return LoadFromFile(explicitConfigPath);

        var searchDir = File.Exists(targetPath)
            ? Path.GetDirectoryName(Path.GetFullPath(targetPath))
            : Directory.Exists(targetPath) ? Path.GetFullPath(targetPath) : Directory.GetCurrentDirectory();

        while (!string.IsNullOrEmpty(searchDir))
        {
            var candidate = Path.Combine(searchDir, ".sqlguard.json");
            if (File.Exists(candidate))
                return LoadFromFile(candidate);

            var parent = Directory.GetParent(searchDir);
            if (parent is null) break;
            searchDir = parent.FullName;
        }

        var cwdCandidate = Path.Combine(Directory.GetCurrentDirectory(), ".sqlguard.json");
        return File.Exists(cwdCandidate) ? LoadFromFile(cwdCandidate) : Default;
    }

    public bool IsRuleDisabled(string ruleId) =>
        Rules.TryGetValue(ruleId, out var mode)
        && (mode.Equals("off", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("none", StringComparison.OrdinalIgnoreCase)
            || mode.Equals("disabled", StringComparison.OrdinalIgnoreCase));

    public Severity ResolveSeverity(string ruleId, Severity defaultSeverity)
    {
        if (!Rules.TryGetValue(ruleId, out var mode))
            return defaultSeverity;

        return mode.ToLowerInvariant() switch
        {
            "error" => Severity.Error,
            "warning" or "warn" => Severity.Warning,
            "info" or "note" => Severity.Info,
            _ => defaultSeverity
        };
    }

    public bool IsPathExcluded(string filePath)
    {
        var normalized = filePath.Replace('\\', '/');
        return ExcludePaths.Any(p =>
            !string.IsNullOrWhiteSpace(p)
            && normalized.Contains(p.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase));
    }
}
