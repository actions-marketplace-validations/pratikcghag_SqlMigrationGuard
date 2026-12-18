using System.Text;
using System.Text.RegularExpressions;
using SqlMigrationGuard.Core.Configuration;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Core.Rules;

public interface IMigrationRule
{
    RuleMetadata Metadata { get; }
    DatabaseDialect SupportedDialect => DatabaseDialect.All;
    IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind);
}

public static class RuleCatalog
{
    public static IReadOnlyList<IMigrationRule> All { get; } =
    [
        new DestructiveDropTableRule(),
        new DestructiveDropColumnRule(),
        new TruncateTableRule(),
        new NonNullableColumnWithoutDefaultRule(),
        new OfflineIndexCreationRule(),
        new AlterColumnLockHazardRule(),
        new ForeignKeyWithoutIndexRule(),
        new RenameBreakingZeroDowntimeRule(),
        new PostgresIndexWithoutConcurrentlyRule(),
        new UnboundedUpdateOrDeleteRule(),
        new AddConstraintWithoutNoCheckRule(),
        new DynamicSqlExecutionRule(),
        new MissingXactAbortRule()
    ];

    internal static int GetLineNumber(string content, int charIndex)
    {
        var line = 1;
        for (var i = 0; i < charIndex && i < content.Length; i++)
        {
            if (content[i] == '\n') line++;
        }
        return line;
    }

    internal static string GetLineSnippet(string content, int lineNumber)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        return lineNumber >= 1 && lineNumber <= lines.Length
            ? lines[lineNumber - 1].Trim()
            : string.Empty;
    }

    internal static bool IsSuppressed(string content, int lineNumber, string ruleId)
    {
        var lines = content.Replace("\r\n", "\n").Split('\n');
        for (var offset = -1; offset <= 0; offset++)
        {
            var idx = lineNumber - 1 + offset;
            if (idx < 0 || idx >= lines.Length) continue;
            var line = lines[idx];
            if (line.Contains("sqlguard-ignore", StringComparison.OrdinalIgnoreCase)
                && (line.Contains(ruleId, StringComparison.OrdinalIgnoreCase) || line.Contains("all", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Blanks out line comments (// or --) and block comments (/* ... */) with spaces while preserving
    /// exact line numbers and character offsets so commented-out DDL never causes false positives.
    /// </summary>
    internal static string StripCommentsPreservingOffsets(string content, MigrationFileKind kind)
    {
        var sb = new StringBuilder(content.Length);
        var i = 0;
        var len = content.Length;

        while (i < len)
        {
            // Block comment /* ... */
            if (i + 1 < len && content[i] == '/' && content[i + 1] == '*')
            {
                sb.Append(' ').Append(' ');
                i += 2;
                while (i < len)
                {
                    if (i + 1 < len && content[i] == '*' && content[i + 1] == '/')
                    {
                        sb.Append(' ').Append(' ');
                        i += 2;
                        break;
                    }
                    sb.Append(content[i] == '\n' ? '\n' : ' ');
                    i++;
                }
                continue;
            }

            // Line comment: // for C#, -- for SQL
            var isLineComment = kind == MigrationFileKind.EfCoreMigration
                ? (i + 1 < len && content[i] == '/' && content[i + 1] == '/')
                : (i + 1 < len && content[i] == '-' && content[i + 1] == '-');

            if (isLineComment)
            {
                while (i < len && content[i] != '\n')
                {
                    sb.Append(' ');
                    i++;
                }
                continue;
            }

            sb.Append(content[i]);
            i++;
        }

        return sb.ToString();
    }

    internal static (string ScopeText, int BaseCharOffset) GetAnalysisScope(string content, MigrationFileKind kind)
    {
        var sanitized = StripCommentsPreservingOffsets(content, kind);
        if (kind != MigrationFileKind.EfCoreMigration)
            return (sanitized, 0);

        var upMatch = Regex.Match(sanitized, @"protected\s+override\s+void\s+Up\s*\(\s*MigrationBuilder\s+\w+\s*\)");
        if (!upMatch.Success)
            return (sanitized, 0);

        var openBrace = sanitized.IndexOf('{', upMatch.Index + upMatch.Length);
        if (openBrace < 0)
            return (sanitized, 0);

        var depth = 0;
        for (var i = openBrace; i < sanitized.Length; i++)
        {
            if (sanitized[i] == '{') depth++;
            else if (sanitized[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return (sanitized[openBrace..(i + 1)], openBrace);
                }
            }
        }

        return (sanitized[openBrace..], openBrace);
    }

    internal static IEnumerable<MigrationFinding> EvaluateRegex(
        RuleMetadata meta,
        string filePath,
        string content,
        MigrationFileKind kind,
        Regex pattern,
        Func<Match, string> messageFactory)
    {
        var (scope, offset) = GetAnalysisScope(content, kind);
        foreach (Match m in pattern.Matches(scope))
        {
            var line = GetLineNumber(content, offset + m.Index);
            if (IsSuppressed(content, line, meta.Id))
                continue;

            yield return new MigrationFinding(
                meta.Id,
                meta.DefaultSeverity,
                filePath,
                line,
                meta.Title,
                messageFactory(m),
                meta.Remediation,
                GetLineSnippet(content, line));
        }
    }
}

internal sealed class DestructiveDropTableRule : IMigrationRule
{
    private static readonly Regex SqlPattern = new(@"\bDROP\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EfPattern = new(@"\.DropTable\s*\(", RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG001",
        Severity.Error,
        "Destructive DROP TABLE detected",
        "Dropping a table in a forward migration causes irreversible data loss and breaks running application instances during rolling deployments.",
        "Use expand-and-contract: stop reading/writing the table in code first, archive/backup data, then drop in a separate follow-up release (or annotate with // sqlguard-ignore: SMG001).");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind) =>
        RuleCatalog.EvaluateRegex(
            Metadata, filePath, content, kind,
            kind == MigrationFileKind.EfCoreMigration ? EfPattern : SqlPattern,
            _ => "Forward migration drops a database table.");
}

internal sealed class DestructiveDropColumnRule : IMigrationRule
{
    private static readonly Regex SqlPattern = new(@"\bDROP\s+COLUMN\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EfPattern = new(@"\.DropColumn\s*\(", RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG002",
        Severity.Error,
        "Destructive DROP COLUMN detected",
        "Dropping a column breaks older app instances still querying that column during zero-downtime / staging-slot swaps.",
        "Remove all application references and deploy first, then drop the column in a subsequent migration.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind) =>
        RuleCatalog.EvaluateRegex(
            Metadata, filePath, content, kind,
            kind == MigrationFileKind.EfCoreMigration ? EfPattern : SqlPattern,
            _ => "Forward migration drops a column that running instances may still select.");
}

internal sealed class TruncateTableRule : IMigrationRule
{
    private static readonly Regex Pattern = new(@"\bTRUNCATE\s+TABLE\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG003",
        Severity.Error,
        "TRUNCATE TABLE detected in migration",
        "TRUNCATE TABLE acquires a schema-modification (Sch-M) lock and irreversibly wipes table data without row-level logging.",
        "Avoid TRUNCATE TABLE in automated migrations; use batched DELETE or an explicit operational runbook.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind) =>
        RuleCatalog.EvaluateRegex(Metadata, filePath, content, kind, Pattern,
            _ => "Migration contains a TRUNCATE TABLE statement.");
}

internal sealed class NonNullableColumnWithoutDefaultRule : IMigrationRule
{
    private static readonly Regex EfAddColPattern = new(@"\.AddColumn\s*<[^>]+>\s*\((?<args>[\s\S]*?)\)\s*;", RegexOptions.Compiled);
    private static readonly Regex SqlAddColPattern = new(@"\bALTER\s+TABLE\s+[^\r\n;]+\bADD\s+(?!CONSTRAINT\b)(?<col>[^;]+);", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG004",
        Severity.Error,
        "Non-nullable column added without default value",
        "Adding a NOT NULL column without a default fails immediately on populated tables in SQL Server and PostgreSQL.",
        "Add the column as nullable first, backfill existing rows in batches, then add a DEFAULT constraint or alter to NOT NULL.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind)
    {
        var (scope, offset) = RuleCatalog.GetAnalysisScope(content, kind);

        if (kind == MigrationFileKind.EfCoreMigration)
        {
            foreach (Match m in EfAddColPattern.Matches(scope))
            {
                var args = m.Groups["args"].Value;
                var isNotNull = Regex.IsMatch(args, @"\bnullable\s*:\s*false\b");
                var hasDefault = Regex.IsMatch(args, @"\b(defaultValue|defaultValueSql|computedColumnSql)\s*:");
                if (!isNotNull || hasDefault) continue;

                var line = RuleCatalog.GetLineNumber(content, offset + m.Index);
                if (RuleCatalog.IsSuppressed(content, line, Metadata.Id)) continue;

                yield return new MigrationFinding(
                    Metadata.Id, Metadata.DefaultSeverity, filePath, line, Metadata.Title,
                    "EF Core AddColumn specifies nullable: false without defaultValue or defaultValueSql.",
                    Metadata.Remediation, RuleCatalog.GetLineSnippet(content, line));
            }
        }
        else
        {
            foreach (Match m in SqlAddColPattern.Matches(scope))
            {
                var col = m.Groups["col"].Value;
                var isNotNull = Regex.IsMatch(col, @"\bNOT\s+NULL\b", RegexOptions.IgnoreCase);
                var hasDefault = Regex.IsMatch(col, @"\bDEFAULT\b|\bIDENTITY\b|\bGENERATED\b", RegexOptions.IgnoreCase);
                if (!isNotNull || hasDefault) continue;

                var line = RuleCatalog.GetLineNumber(content, offset + m.Index);
                if (RuleCatalog.IsSuppressed(content, line, Metadata.Id)) continue;

                yield return new MigrationFinding(
                    Metadata.Id, Metadata.DefaultSeverity, filePath, line, Metadata.Title,
                    "SQL ALTER TABLE ADD defines a NOT NULL column without a DEFAULT constraint.",
                    Metadata.Remediation, RuleCatalog.GetLineSnippet(content, line));
            }
        }
    }
}

internal sealed class OfflineIndexCreationRule : IMigrationRule
{
    private static readonly Regex SqlCreateIndexPattern = new(@"\bCREATE\s+(?:UNIQUE\s+)?(?:NONCLUSTERED\s+)?INDEX\b(?<body>[^;]+);", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public RuleMetadata Metadata { get; } = new(
        "SMG005",
        Severity.Warning,
        "SQL Server CREATE INDEX without ONLINE = ON",
        "Creating an index offline in SQL Server blocks concurrent writes on large tables for the duration of the build.",
        "Add WITH (ONLINE = ON) on Azure SQL / SQL Server Enterprise, or schedule during a maintenance window.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind)
    {
        if (kind != MigrationFileKind.TSqlScript)
            yield break;

        var (scope, _) = RuleCatalog.GetAnalysisScope(content, kind);
        foreach (Match m in SqlCreateIndexPattern.Matches(scope))
        {
            var body = m.Groups["body"].Value;
            if (Regex.IsMatch(body, @"\bONLINE\s*=\s*ON\b|\bCONCURRENTLY\b", RegexOptions.IgnoreCase))
                continue;

            var line = RuleCatalog.GetLineNumber(content, m.Index);
            if (RuleCatalog.IsSuppressed(content, line, Metadata.Id)) continue;

            yield return new MigrationFinding(
                Metadata.Id, Metadata.DefaultSeverity, filePath, line, Metadata.Title,
                "CREATE INDEX statement omits WITH (ONLINE = ON), which can block table writes in SQL Server.",
                Metadata.Remediation, RuleCatalog.GetLineSnippet(content, line));
        }
    }
}

internal sealed class AlterColumnLockHazardRule : IMigrationRule
{
    private static readonly Regex SqlPattern = new(@"\bALTER\s+COLUMN\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EfPattern = new(@"\.AlterColumn\s*<", RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG006",
        Severity.Warning,
        "ALTER COLUMN lock / table-rebuild hazard",
        "Changing a column's data type, length, or nullability can trigger a full table scan or Sch-M / ACCESS EXCLUSIVE lock.",
        "Verify whether the change is metadata-only; for type changes on large tables, use an expand-and-contract shadow column.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind) =>
        RuleCatalog.EvaluateRegex(
            Metadata, filePath, content, kind,
            kind == MigrationFileKind.EfCoreMigration ? EfPattern : SqlPattern,
            _ => "Migration alters an existing column definition (verify lock duration on production row counts).");
}

internal sealed class ForeignKeyWithoutIndexRule : IMigrationRule
{
    private static readonly Regex EfAddFkPattern = new(@"\.AddForeignKey\s*\((?<args>[\s\S]*?)\)\s*;", RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG007",
        Severity.Warning,
        "Foreign key added without a matching index",
        "SQL Server and PostgreSQL do not automatically index foreign key columns; missing FK indexes cause full table scans on joins and parent deletes.",
        "Add a corresponding CreateIndex(...) on the foreign key column(s) in the same migration.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind)
    {
        if (kind != MigrationFileKind.EfCoreMigration)
            yield break;

        var (scope, offset) = RuleCatalog.GetAnalysisScope(content, kind);
        var hasAnyCreateIndex = scope.Contains(".CreateIndex(", StringComparison.Ordinal);

        foreach (Match m in EfAddFkPattern.Matches(scope))
        {
            var colMatch = Regex.Match(m.Groups["args"].Value, @"column\s*:\s*""(?<col>[^""]+)""");
            var colName = colMatch.Success ? colMatch.Groups["col"].Value : null;

            if (hasAnyCreateIndex && colName is not null && scope.Contains($@"""{colName}""", StringComparison.Ordinal)
                && Regex.IsMatch(scope, $@"\.CreateIndex\s*\([\s\S]*?""{Regex.Escape(colName)}"""))
            {
                continue;
            }

            var line = RuleCatalog.GetLineNumber(content, offset + m.Index);
            if (RuleCatalog.IsSuppressed(content, line, Metadata.Id)) continue;

            yield return new MigrationFinding(
                Metadata.Id, Metadata.DefaultSeverity, filePath, line, Metadata.Title,
                colName is null
                    ? "AddForeignKey call has no matching CreateIndex in Up()."
                    : $"AddForeignKey on column '{colName}' has no matching CreateIndex in Up().",
                Metadata.Remediation, RuleCatalog.GetLineSnippet(content, line));
        }
    }
}

internal sealed class RenameBreakingZeroDowntimeRule : IMigrationRule
{
    private static readonly Regex SqlPattern = new(@"\bsp_rename\b|\bRENAME\s+(?:TO|COLUMN)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EfPattern = new(@"\.(RenameTable|RenameColumn)\s*\(", RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG008",
        Severity.Warning,
        "In-place rename breaks zero-downtime deployments",
        "Renaming a table or column breaks active application instances expecting the previous identifier during rolling updates.",
        "Add the new column/table, dual-write or view-alias during transition, deploy app changes, then drop the old name later.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind) =>
        RuleCatalog.EvaluateRegex(
            Metadata, filePath, content, kind,
            kind == MigrationFileKind.EfCoreMigration ? EfPattern : SqlPattern,
            _ => "In-place table/column rename detected; verify zero-downtime compatibility.");
}

internal sealed class PostgresIndexWithoutConcurrentlyRule : IMigrationRule
{
    private static readonly Regex PgCreateIndexPattern = new(@"\bCREATE\s+(?:UNIQUE\s+)?INDEX\b(?<body>[^;]+);", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public DatabaseDialect SupportedDialect => DatabaseDialect.PostgreSql;

    public RuleMetadata Metadata { get; } = new(
        "SMG009",
        Severity.Warning,
        "PostgreSQL CREATE INDEX without CONCURRENTLY",
        "Standard CREATE INDEX in PostgreSQL acquires a SHARE lock that blocks all INSERT/UPDATE/DELETE operations until index creation completes.",
        "Use CREATE INDEX CONCURRENTLY (outside a transaction block) on populated PostgreSQL tables.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind)
    {
        if (kind != MigrationFileKind.TSqlScript)
            yield break;

        var (scope, _) = RuleCatalog.GetAnalysisScope(content, kind);
        foreach (Match m in PgCreateIndexPattern.Matches(scope))
        {
            var body = m.Groups["body"].Value;
            if (Regex.IsMatch(body, @"\bCONCURRENTLY\b|\bONLINE\s*=\s*ON\b|\bNONCLUSTERED\b|\bCLUSTERED\b", RegexOptions.IgnoreCase))
                continue;

            var line = RuleCatalog.GetLineNumber(content, m.Index);
            if (RuleCatalog.IsSuppressed(content, line, Metadata.Id)) continue;

            yield return new MigrationFinding(
                Metadata.Id, Metadata.DefaultSeverity, filePath, line, Metadata.Title,
                "CREATE INDEX statement omits CONCURRENTLY, blocking concurrent writes on PostgreSQL tables.",
                Metadata.Remediation, RuleCatalog.GetLineSnippet(content, line));
        }
    }
}

internal sealed class UnboundedUpdateOrDeleteRule : IMigrationRule
{
    private static readonly Regex Pattern = new(@"\b(?<verb>UPDATE\s+[\w\.\[\]""]+\s+SET\b|DELETE\s+FROM\s+[\w\.\[\]""]+)(?<body>[^;]*);", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public RuleMetadata Metadata { get; } = new(
        "SMG010",
        Severity.Error,
        "Unbounded UPDATE / DELETE without WHERE clause",
        "An UPDATE or DELETE statement without a WHERE clause mutates or wipes every row in the table and can exhaust the transaction log.",
        "Add an explicit WHERE filter or batch updates in chunks (e.g. TOP (10000)) with explicit targeting.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind)
    {
        if (kind != MigrationFileKind.TSqlScript)
            yield break;

        var (scope, _) = RuleCatalog.GetAnalysisScope(content, kind);
        foreach (Match m in Pattern.Matches(scope))
        {
            if (Regex.IsMatch(m.Groups["body"].Value, @"\bWHERE\b", RegexOptions.IgnoreCase))
                continue;

            var line = RuleCatalog.GetLineNumber(content, m.Index);
            if (RuleCatalog.IsSuppressed(content, line, Metadata.Id)) continue;

            yield return new MigrationFinding(
                Metadata.Id, Metadata.DefaultSeverity, filePath, line, Metadata.Title,
                "Migration contains an UPDATE or DELETE statement with no WHERE clause.",
                Metadata.Remediation, RuleCatalog.GetLineSnippet(content, line));
        }
    }
}

internal sealed class AddConstraintWithoutNoCheckRule : IMigrationRule
{
    private static readonly Regex Pattern = new(@"\bALTER\s+TABLE\s+[^\r\n;]+\bADD\s+CONSTRAINT\b(?<body>[^;]+);", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public RuleMetadata Metadata { get; } = new(
        "SMG011",
        Severity.Warning,
        "ADD CONSTRAINT without WITH NOCHECK",
        "Adding a CHECK or FOREIGN KEY constraint with validation scans the entire table under a schema-modification (Sch-M) lock in SQL Server.",
        "Use ALTER TABLE ... WITH NOCHECK ADD CONSTRAINT ..., then run ALTER TABLE ... WITH CHECK CHECK CONSTRAINT ... separately.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind)
    {
        if (kind != MigrationFileKind.TSqlScript)
            yield break;

        var (scope, _) = RuleCatalog.GetAnalysisScope(content, kind);
        foreach (Match m in Pattern.Matches(scope))
        {
            var full = m.Value;
            if (Regex.IsMatch(full, @"\bWITH\s+NOCHECK\b|\bDEFAULT\b|\bPRIMARY\s+KEY\b", RegexOptions.IgnoreCase))
                continue;

            var line = RuleCatalog.GetLineNumber(content, m.Index);
            if (RuleCatalog.IsSuppressed(content, line, Metadata.Id)) continue;

            yield return new MigrationFinding(
                Metadata.Id, Metadata.DefaultSeverity, filePath, line, Metadata.Title,
                "ALTER TABLE ADD CONSTRAINT validates existing rows under a Sch-M lock (missing WITH NOCHECK).",
                Metadata.Remediation, RuleCatalog.GetLineSnippet(content, line));
        }
    }
}

internal sealed class DynamicSqlExecutionRule : IMigrationRule
{
    private static readonly Regex Pattern = new(@"\bsp_executesql\b|\bEXEC\s*\(", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public RuleMetadata Metadata { get; } = new(
        "SMG012",
        Severity.Warning,
        "Dynamic SQL execution inside migration",
        "Dynamic SQL (sp_executesql / EXEC(...)) hides schema mutations from static analysis and code review.",
        "Prefer explicit, static DDL statements in migrations so reviewers and automated gates can verify safety.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind) =>
        kind == MigrationFileKind.TSqlScript
            ? RuleCatalog.EvaluateRegex(Metadata, filePath, content, kind, Pattern,
                _ => "Dynamic SQL execution detected inside migration script.")
            : [];
}

internal sealed class MissingXactAbortRule : IMigrationRule
{
    private static readonly Regex DdlStatementPattern = new(@"\b(ALTER\s+TABLE|CREATE\s+TABLE|DROP\s+TABLE|CREATE\s+(?:UNIQUE\s+)?(?:NONCLUSTERED\s+)?INDEX)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public RuleMetadata Metadata { get; } = new(
        "SMG013",
        Severity.Info,
        "Multi-statement T-SQL script missing SET XACT_ABORT ON",
        "Without SET XACT_ABORT ON in SQL Server, a runtime error mid-batch can leave a transaction open or partially applied.",
        "Add SET XACT_ABORT ON; at the top of multi-statement transactional T-SQL migration scripts.");

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind)
    {
        if (kind != MigrationFileKind.TSqlScript)
            yield break;

        var (scope, _) = RuleCatalog.GetAnalysisScope(content, kind);
        if (Regex.IsMatch(scope, @"\bSET\s+XACT_ABORT\s+ON\b", RegexOptions.IgnoreCase))
            yield break;

        if (!Regex.IsMatch(scope, @"\bBEGIN\s+TRAN", RegexOptions.IgnoreCase))
            yield break;

        if (DdlStatementPattern.Matches(scope).Count < 2)
            yield break;

        if (RuleCatalog.IsSuppressed(content, 1, Metadata.Id))
            yield break;

        yield return new MigrationFinding(
            Metadata.Id, Metadata.DefaultSeverity, filePath, 1, Metadata.Title,
            "Multi-statement transactional T-SQL script does not enable SET XACT_ABORT ON.",
            Metadata.Remediation, RuleCatalog.GetLineSnippet(content, 1));
    }
}
