using System.Text.Json;
using System.Text.Json.Serialization;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Parsing;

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

    /// <summary>
    /// Optional target database engine edition/version, e.g.:
    /// "azure-sql", "sqlserver-enterprise", "sqlserver-standard", "postgresql-16", "postgresql-11+".
    /// </summary>
    public string? EngineEdition { get; set; }

    /// <summary>
    /// High-traffic or compliance-critical tables (e.g. "Orders", "LedgerEntries", "Users")
    /// where any Warning/Info finding is automatically escalated to Error.
    /// </summary>
    public List<string> ProtectedTables { get; set; } = [];

    /// <summary>
    /// Optional explicit path to a .sqlguard.baseline.json file.
    /// </summary>
    public string? BaselinePath { get; set; }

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

    [JsonIgnore]
    public bool IsSqlServerStandardEdition =>
        !string.IsNullOrWhiteSpace(EngineEdition)
        && (EngineEdition.Equals("sqlserver-standard", StringComparison.OrdinalIgnoreCase)
            || EngineEdition.Equals("mssql-standard", StringComparison.OrdinalIgnoreCase)
            || EngineEdition.Equals("sqlserver-express", StringComparison.OrdinalIgnoreCase));

    [JsonIgnore]
    public bool IsPostgres11OrLater
    {
        get
        {
            if (string.IsNullOrWhiteSpace(EngineEdition))
                return false;

            var norm = EngineEdition.Trim().ToLowerInvariant();
            if (norm is "postgresql-11+" or "postgres-11+" or "pg11+")
                return true;

            foreach (var prefix in new[] { "postgresql-", "postgres-", "pg-", "pg" })
            {
                if (norm.StartsWith(prefix, StringComparison.Ordinal))
                {
                    var verPart = norm[prefix.Length..].TrimEnd('+').Split('.')[0];
                    if (int.TryParse(verPart, out var major) && major >= 11)
                        return true;
                }
            }

            return false;
        }
    }

    public bool IsProtectedTable(string? tableName)
    {
        if (ProtectedTables.Count == 0 || string.IsNullOrWhiteSpace(tableName))
            return false;

        var normalizedTarget = ParsedMigration.NormalizeIdentifier(tableName);
        if (string.IsNullOrEmpty(normalizedTarget))
            return false;

        return ProtectedTables.Any(p =>
            string.Equals(ParsedMigration.NormalizeIdentifier(p), normalizedTarget, StringComparison.OrdinalIgnoreCase));
    }

    public static SqlGuardConfig LoadFromFile(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Config file not found: {filePath}", filePath);

        var json = File.ReadAllText(filePath);
        var cfg = JsonSerializer.Deserialize<SqlGuardConfig>(json, JsonOptions) ?? new SqlGuardConfig();
        if (string.IsNullOrWhiteSpace(cfg.BaselinePath))
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (!string.IsNullOrEmpty(dir))
            {
                var siblingBaseline = Path.Combine(dir, BaselineStore.DefaultFileName);
                if (File.Exists(siblingBaseline))
                    cfg.BaselinePath = siblingBaseline;
            }
        }
        return cfg;
    }

    public static SqlGuardConfig DiscoverOrDefault(string targetPath, string? explicitConfigPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitConfigPath))
            return LoadFromFile(explicitConfigPath);

        var searchDir = File.Exists(targetPath)
            ? Path.GetDirectoryName(Path.GetFullPath(targetPath))
            : Directory.Exists(targetPath) ? Path.GetFullPath(targetPath) : Directory.GetCurrentDirectory();

        string? discoveredBaseline = null;
        var walkDir = searchDir;
        while (!string.IsNullOrEmpty(walkDir))
        {
            discoveredBaseline ??= File.Exists(Path.Combine(walkDir, BaselineStore.DefaultFileName))
                ? Path.Combine(walkDir, BaselineStore.DefaultFileName)
                : null;

            var candidate = Path.Combine(walkDir, ".sqlguard.json");
            if (File.Exists(candidate))
            {
                var cfg = LoadFromFile(candidate);
                cfg.BaselinePath ??= discoveredBaseline;
                return cfg;
            }

            var parent = Directory.GetParent(walkDir);
            if (parent is null) break;
            walkDir = parent.FullName;
        }

        var cwdCandidate = Path.Combine(Directory.GetCurrentDirectory(), ".sqlguard.json");
        if (File.Exists(cwdCandidate))
        {
            var cfg = LoadFromFile(cwdCandidate);
            cfg.BaselinePath ??= discoveredBaseline;
            return cfg;
        }

        var cwdBaseline = Path.Combine(Directory.GetCurrentDirectory(), BaselineStore.DefaultFileName);
        discoveredBaseline ??= File.Exists(cwdBaseline) ? cwdBaseline : null;

        return discoveredBaseline is not null
            ? new SqlGuardConfig { BaselinePath = discoveredBaseline }
            : Default;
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
