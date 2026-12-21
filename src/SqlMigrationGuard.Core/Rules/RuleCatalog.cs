using System.Text;
using SqlMigrationGuard.Core.Configuration;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Parsing;

namespace SqlMigrationGuard.Core.Rules;

public interface IMigrationRule
{
    RuleMetadata Metadata { get; }
    DatabaseDialect SupportedDialect => DatabaseDialect.All;
    IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind);
    IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed) =>
        Evaluate(filePath, content, kind);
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
        new MissingXactAbortRule(),
        new MissingLockTimeoutRule(),
        new DropIndexLockHazardRule(),
        new UnbatchedDataMigrationRule(),
        new UnboundedMaxVarcharRule(),
        new SelectStarInSchemaObjectRule(),
        new DuplicateIndexRule(),
        new MissingPrimaryKeyRule()
    ];

    public static IMigrationRule? FindById(string ruleId) =>
        All.FirstOrDefault(r => r.Metadata.Id.Equals(ruleId, StringComparison.OrdinalIgnoreCase));

    internal static ParsedMigration ParseForKind(string content, MigrationFileKind kind) =>
        kind == MigrationFileKind.EfCoreMigration
            ? RoslynEfCoreAnalyzer.Parse(content)
            : TSqlAstAnalyzer.Parse(content);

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

        // File-level suppression in first 3 lines: -- sqlguard-ignore-file SMG001 or // sqlguard-ignore-file all
        for (var i = 0; i < Math.Min(3, lines.Length); i++)
        {
            var header = lines[i];
            if (header.Contains("sqlguard-ignore-file", StringComparison.OrdinalIgnoreCase)
                && (header.Contains(ruleId, StringComparison.OrdinalIgnoreCase) || header.Contains("all", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        // Inline or previous-line suppression: -- sqlguard-ignore SMG004: reason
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
    /// exact line numbers and character offsets.
    /// </summary>
    internal static string StripCommentsPreservingOffsets(string content, MigrationFileKind kind)
    {
        var sb = new StringBuilder(content.Length);
        var i = 0;
        var len = content.Length;

        while (i < len)
        {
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

    internal static MigrationFinding? CreateFindingIfNotSuppressed(
        RuleMetadata meta,
        string filePath,
        string content,
        int line,
        string message,
        string? targetTable = null)
    {
        if (IsSuppressed(content, line, meta.Id))
            return null;

        return new MigrationFinding(
            meta.Id,
            meta.DefaultSeverity,
            filePath,
            line,
            meta.Title,
            message,
            meta.Remediation,
            GetLineSnippet(content, line),
            targetTable);
    }
}

internal abstract class AstMigrationRule : IMigrationRule
{
    public abstract RuleMetadata Metadata { get; }
    public virtual DatabaseDialect SupportedDialect => DatabaseDialect.All;

    public IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind) =>
        Evaluate(filePath, content, kind, RuleCatalog.ParseForKind(content, kind));

    public abstract IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed);
}

internal sealed class DestructiveDropTableRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG001",
        Severity.Error,
        "Destructive DROP TABLE detected",
        "Dropping a table in a forward migration causes irreversible data loss and breaks running application instances during rolling deployments.",
        "Use expand-and-contract: stop reading/writing the table in code first, archive/backup data, then drop in a separate follow-up release (or annotate with // sqlguard-ignore: SMG001).");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.DropTables)
        {
            var detail = string.IsNullOrEmpty(op.TableName)
                ? "Forward migration drops a database table."
                : op.FromEmbeddedSql
                    ? $"Embedded migrationBuilder.Sql() drops table '{op.TableName}'."
                    : $"Forward migration drops table '{op.TableName}'.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class DestructiveDropColumnRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG002",
        Severity.Error,
        "Destructive DROP COLUMN detected",
        "Dropping a column breaks older app instances still querying that column during zero-downtime / staging-slot swaps.",
        "Remove all application references and deploy first, then drop the column in a subsequent migration.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.DropColumns)
        {
            var detail = string.IsNullOrEmpty(op.ColumnName)
                ? "Forward migration drops a column that running instances may still select."
                : $"Forward migration drops column '{op.ColumnName}' that running instances may still select.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class TruncateTableRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG003",
        Severity.Error,
        "TRUNCATE TABLE detected in migration",
        "TRUNCATE TABLE acquires a schema-modification (Sch-M) lock and irreversibly wipes table data without row-level logging.",
        "Avoid TRUNCATE TABLE in automated migrations; use batched DELETE or an explicit operational runbook.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.TruncateTables)
        {
            var detail = string.IsNullOrEmpty(op.TableName)
                ? "Migration contains a TRUNCATE TABLE statement."
                : $"Migration truncates table '{op.TableName}'.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class NonNullableColumnWithoutDefaultRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG004",
        Severity.Error,
        "Non-nullable column added without default value",
        "Adding a NOT NULL column without a default fails immediately on populated tables in SQL Server and PostgreSQL.",
        "Add the column as nullable first, backfill existing rows in batches, then add a DEFAULT constraint or alter to NOT NULL.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.AddColumns)
        {
            if (!op.IsNotNull || op.HasDefaultOrIdentity)
                continue;

            // Stateful schema context: if the table was just created in this same migration, it is empty.
            if (parsed.WasTableCreatedEarlier(op.TableName, op.LineNumber))
                continue;

            var detail = kind == MigrationFileKind.EfCoreMigration && !op.FromEmbeddedSql
                ? $"EF Core AddColumn '{op.ColumnName}' on '{op.TableName}' specifies nullable: false without defaultValue or defaultValueSql."
                : $"SQL ALTER TABLE '{op.TableName}' ADD '{op.ColumnName}' defines a NOT NULL column without a DEFAULT constraint.";

            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class OfflineIndexCreationRule : AstMigrationRule
{
    public override DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public override RuleMetadata Metadata { get; } = new(
        "SMG005",
        Severity.Warning,
        "SQL Server CREATE INDEX without ONLINE = ON",
        "Creating an index offline in SQL Server blocks concurrent writes on large tables for the duration of the build.",
        "Add WITH (ONLINE = ON) on Azure SQL / SQL Server Enterprise, or schedule during a maintenance window.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.CreateIndexes)
        {
            if (kind == MigrationFileKind.EfCoreMigration && !op.FromEmbeddedSql)
                continue;

            if (op.HasOnlineOn || op.HasConcurrently)
                continue;

            if (parsed.WasTableCreatedEarlier(op.TableName, op.LineNumber))
                continue;

            var finding = RuleCatalog.CreateFindingIfNotSuppressed(
                Metadata, filePath, content, op.LineNumber,
                "CREATE INDEX statement omits WITH (ONLINE = ON), which can block table writes in SQL Server.",
                op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class AlterColumnLockHazardRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG006",
        Severity.Warning,
        "ALTER COLUMN lock / table-rebuild hazard",
        "Changing a column's data type, length, or nullability can trigger a full table scan or Sch-M / ACCESS EXCLUSIVE lock.",
        "Verify whether the change is metadata-only; for type changes on large tables, use an expand-and-contract shadow column.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.AlterColumns)
        {
            if (parsed.WasTableCreatedEarlier(op.TableName, op.LineNumber))
                continue;

            var detail = string.IsNullOrEmpty(op.ColumnName)
                ? "Migration alters an existing column definition (verify lock duration on production row counts)."
                : $"Migration alters existing column '{op.ColumnName}' (verify lock duration on production row counts).";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class ForeignKeyWithoutIndexRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG007",
        Severity.Warning,
        "Foreign key added without a matching index",
        "SQL Server and PostgreSQL do not automatically index foreign key columns; missing FK indexes cause full table scans on joins and parent deletes.",
        "Add a corresponding CreateIndex(...) / CREATE INDEX on the foreign key column(s) in the same migration.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.AddForeignKeys)
        {
            var allIndexed = op.Columns.Count > 0 && op.Columns.All(c => parsed.IsColumnIndexed(op.TableName, c));
            if (allIndexed)
                continue;

            var colLabel = op.Columns.Count > 0 ? string.Join(", ", op.Columns) : null;
            var detail = colLabel is null
                ? "Foreign key constraint has no matching index in this migration."
                : $"Foreign key on column '{colLabel}' has no matching index in this migration.";

            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class RenameBreakingZeroDowntimeRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG008",
        Severity.Warning,
        "In-place rename breaks zero-downtime deployments",
        "Renaming a table or column breaks active application instances expecting the previous identifier during rolling updates.",
        "Add the new column/table, dual-write or view-alias during transition, deploy app changes, then drop the old name later.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.Renames)
        {
            var detail = string.IsNullOrEmpty(op.Target)
                ? $"In-place rename ({op.Kind}) detected; verify zero-downtime compatibility."
                : $"In-place {op.Kind} on '{op.Target}' detected; verify zero-downtime compatibility.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.Target);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class PostgresIndexWithoutConcurrentlyRule : AstMigrationRule
{
    public override DatabaseDialect SupportedDialect => DatabaseDialect.PostgreSql;

    public override RuleMetadata Metadata { get; } = new(
        "SMG009",
        Severity.Warning,
        "PostgreSQL CREATE INDEX without CONCURRENTLY",
        "Standard CREATE INDEX in PostgreSQL acquires a SHARE lock that blocks all INSERT/UPDATE/DELETE operations until index creation completes.",
        "Use CREATE INDEX CONCURRENTLY (outside a transaction block) on populated PostgreSQL tables.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.CreateIndexes)
        {
            if (kind == MigrationFileKind.EfCoreMigration && !op.FromEmbeddedSql)
                continue;

            if (op.HasConcurrently || op.HasOnlineOn || op.IsClusteredOrNonClusteredExplicit)
                continue;

            if (parsed.WasTableCreatedEarlier(op.TableName, op.LineNumber))
                continue;

            var finding = RuleCatalog.CreateFindingIfNotSuppressed(
                Metadata, filePath, content, op.LineNumber,
                "CREATE INDEX statement omits CONCURRENTLY, blocking concurrent writes on PostgreSQL tables.",
                op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class UnboundedUpdateOrDeleteRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG010",
        Severity.Error,
        "Unbounded UPDATE / DELETE without WHERE clause",
        "An UPDATE or DELETE statement without a WHERE clause mutates or wipes every row in the table and can exhaust the transaction log.",
        "Add an explicit WHERE filter or batch updates in chunks (e.g. TOP (10000)) with explicit targeting.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.Mutations)
        {
            if (op.HasWhereClause)
                continue;

            var detail = string.IsNullOrEmpty(op.TableName)
                ? $"Migration contains an unbounded {op.Verb} statement with no WHERE clause."
                : $"Migration contains an unbounded {op.Verb} on '{op.TableName}' with no WHERE clause.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class AddConstraintWithoutNoCheckRule : AstMigrationRule
{
    public override DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public override RuleMetadata Metadata { get; } = new(
        "SMG011",
        Severity.Warning,
        "ADD CONSTRAINT without WITH NOCHECK",
        "Adding a CHECK or FOREIGN KEY constraint with validation scans the entire table under a schema-modification (Sch-M) lock in SQL Server.",
        "Use ALTER TABLE ... WITH NOCHECK ADD CONSTRAINT ..., then run ALTER TABLE ... WITH CHECK CHECK CONSTRAINT ... separately.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.AddConstraints)
        {
            if (op.IsWithNoCheck || op.IsPrimaryKeyOrDefault)
                continue;

            if (parsed.WasTableCreatedEarlier(op.TableName, op.LineNumber))
                continue;

            var finding = RuleCatalog.CreateFindingIfNotSuppressed(
                Metadata, filePath, content, op.LineNumber,
                "ALTER TABLE ADD CONSTRAINT validates existing rows under a Sch-M lock (missing WITH NOCHECK).",
                op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class DynamicSqlExecutionRule : AstMigrationRule
{
    public override DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public override RuleMetadata Metadata { get; } = new(
        "SMG012",
        Severity.Warning,
        "Dynamic SQL execution inside migration",
        "Dynamic SQL (sp_executesql / EXEC(...)) hides schema mutations from static analysis and code review.",
        "Prefer explicit, static DDL statements in migrations so reviewers and automated gates can verify safety.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.DynamicSqlCalls)
        {
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(
                Metadata, filePath, content, op.LineNumber,
                $"Dynamic SQL execution ({op.Form}) detected inside migration script.");
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class MissingXactAbortRule : AstMigrationRule
{
    public override DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public override RuleMetadata Metadata { get; } = new(
        "SMG013",
        Severity.Info,
        "Multi-statement T-SQL script missing SET XACT_ABORT ON",
        "Without SET XACT_ABORT ON in SQL Server, a runtime error mid-batch can leave a transaction open or partially applied.",
        "Add SET XACT_ABORT ON; at the top of multi-statement transactional T-SQL migration scripts.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        if (kind != MigrationFileKind.TSqlScript)
            yield break;

        if (parsed.HasXactAbortOn || !parsed.HasBeginTransaction || parsed.DdlStatementCount < 2)
            yield break;

        var finding = RuleCatalog.CreateFindingIfNotSuppressed(
            Metadata, filePath, content, 1,
            "Multi-statement transactional T-SQL script does not enable SET XACT_ABORT ON.");
        if (finding is not null) yield return finding;
    }
}

internal sealed class MissingLockTimeoutRule : AstMigrationRule
{
    public override DatabaseDialect SupportedDialect => DatabaseDialect.SqlServer;

    public override RuleMetadata Metadata { get; } = new(
        "SMG014",
        Severity.Info,
        "DDL script missing SET LOCK_TIMEOUT guard",
        "Running ALTER/DROP/CREATE INDEX without SET LOCK_TIMEOUT can queue indefinitely behind long-running queries and trigger a cascading blocking chain.",
        "Add SET LOCK_TIMEOUT 5000; (e.g., 5 seconds) before DDL so blocked migrations fail fast and retry safely.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        if (kind != MigrationFileKind.TSqlScript)
            yield break;

        if (parsed.HasLockTimeout || !parsed.HasBeginTransaction)
            yield break;

        var hasExistingTableDdl = parsed.AlterColumns.Count > 0
            || parsed.DropTables.Count > 0
            || parsed.DropColumns.Count > 0
            || parsed.AddConstraints.Count > 0;

        if (!hasExistingTableDdl)
            yield break;

        var line = parsed.FirstDdlLineNumber > 0 ? parsed.FirstDdlLineNumber : 1;
        var finding = RuleCatalog.CreateFindingIfNotSuppressed(
            Metadata, filePath, content, line,
            "Schema-modifying DDL script does not set SET LOCK_TIMEOUT to prevent blocking chains.");
        if (finding is not null) yield return finding;
    }
}

internal sealed class DropIndexLockHazardRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG015",
        Severity.Warning,
        "DROP INDEX detected in migration",
        "Dropping an index offline can acquire table locks and immediately regress production query plans that still depend on it.",
        "Verify index usage stats (sys.dm_db_index_usage_stats / pg_stat_user_indexes) and drop with ONLINE = ON or CONCURRENTLY.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.DropIndexes)
        {
            if (op.IsOnlineOrConcurrent)
                continue;

            var detail = string.IsNullOrEmpty(op.IndexName)
                ? "Migration drops an index without ONLINE = ON / CONCURRENTLY."
                : $"Migration drops index '{op.IndexName}' without ONLINE = ON / CONCURRENTLY.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class UnbatchedDataMigrationRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG016",
        Severity.Warning,
        "Unbatched UPDATE / DELETE backfill in migration",
        "A single large UPDATE or DELETE with a WHERE clause inside a migration can cause lock escalation and transaction log exhaustion on big tables.",
        "Batch data backfills in a loop (e.g., UPDATE TOP (5000) ... WHERE ... while @@ROWCOUNT > 0) or run an out-of-band backfill job.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.Mutations)
        {
            if (!op.HasWhereClause || op.HasBatchLimit)
                continue;

            var detail = string.IsNullOrEmpty(op.TableName)
                ? $"Filtered {op.Verb} inside migration has no TOP/batch limit; verify row count to avoid lock escalation."
                : $"Filtered {op.Verb} on '{op.TableName}' has no TOP/batch limit; verify row count to avoid lock escalation.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class UnboundedMaxVarcharRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG017",
        Severity.Info,
        "Unbounded NVARCHAR(MAX) / VARCHAR(MAX) column added",
        "Unbounded MAX string columns inflate SQL Server memory grants, cannot be indexed as key columns, and often indicate a missing MaxLength constraint.",
        "Specify an explicit bounded length (e.g., NVARCHAR(256) or [MaxLength(256)]) unless the column genuinely stores large payloads.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.AddColumns)
        {
            if (!op.IsUnboundedMax)
                continue;

            var detail = string.IsNullOrEmpty(op.ColumnName)
                ? "Migration adds an unbounded NVARCHAR(MAX)/VARCHAR(MAX) column."
                : $"Column '{op.ColumnName}' uses unbounded NVARCHAR(MAX)/VARCHAR(MAX).";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class SelectStarInSchemaObjectRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG018",
        Severity.Warning,
        "SELECT * used in schema object or INSERT",
        "Using SELECT * inside CREATE VIEW or INSERT ... SELECT couples the migration to physical column order and breaks silently when columns change.",
        "List column names explicitly in CREATE VIEW and INSERT ... SELECT statements.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.SelectStars)
        {
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(
                Metadata, filePath, content, op.LineNumber,
                $"SELECT * detected inside {op.Context}; specify explicit column names.");
            if (finding is not null) yield return finding;
        }
    }
}

internal sealed class DuplicateIndexRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG019",
        Severity.Warning,
        "Duplicate / redundant index on same table and columns",
        "Creating an index on the exact same table and column list already indexed earlier wastes storage and slows down every INSERT/UPDATE/DELETE.",
        "Reuse the existing index or consolidate covering INCLUDE columns instead of creating a duplicate index.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        var seenInCurrentFile = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var op in parsed.CreateIndexes)
        {
            var sig = SchemaTimeline.BuildIndexSignature(op.TableName, op.Columns);
            if (string.IsNullOrEmpty(sig)) continue;

            var priorSource = parsed.PriorTimeline?.FindDuplicateIndexSource(op.TableName, op.Columns);
            if (priorSource is not null)
            {
                var finding = RuleCatalog.CreateFindingIfNotSuppressed(
                    Metadata, filePath, content, op.LineNumber,
                    $"Index on {sig} duplicates an index already defined in {priorSource}.");
                if (finding is not null) yield return finding;
                continue;
            }

            if (seenInCurrentFile.TryGetValue(sig, out var firstLine))
            {
                var finding = RuleCatalog.CreateFindingIfNotSuppressed(
                    Metadata, filePath, content, op.LineNumber,
                    $"Index on {sig} duplicates an index already defined earlier in this migration (line {firstLine}).");
                if (finding is not null) yield return finding;
                continue;
            }

            seenInCurrentFile[sig] = op.LineNumber;
        }
    }
}

internal sealed class MissingPrimaryKeyRule : AstMigrationRule
{
    public override RuleMetadata Metadata { get; } = new(
        "SMG020",
        Severity.Warning,
        "CREATE TABLE missing PRIMARY KEY",
        "Tables without a PRIMARY KEY become SQL Server heaps (causing forwarded-record fragmentation) and break logical replication / CDC in PostgreSQL and Azure SQL.",
        "Define an explicit PRIMARY KEY constraint on every table created in migrations.");

    public override IEnumerable<MigrationFinding> Evaluate(string filePath, string content, MigrationFileKind kind, ParsedMigration parsed)
    {
        foreach (var op in parsed.CreateTables)
        {
            if (op.HasPrimaryKey)
                continue;

            // Check if a PRIMARY KEY constraint was added later in the same migration on this table.
            var hasLaterPk = parsed.AddConstraints.Any(c =>
                c.IsPrimaryKeyOrDefault
                && string.Equals(ParsedMigration.NormalizeIdentifier(c.TableName), ParsedMigration.NormalizeIdentifier(op.TableName), StringComparison.OrdinalIgnoreCase));
            if (hasLaterPk)
                continue;

            var detail = string.IsNullOrEmpty(op.TableName)
                ? "CREATE TABLE defines no PRIMARY KEY constraint."
                : $"Table '{op.TableName}' is created without a PRIMARY KEY constraint.";
            var finding = RuleCatalog.CreateFindingIfNotSuppressed(Metadata, filePath, content, op.LineNumber, detail, op.TableName);
            if (finding is not null) yield return finding;
        }
    }
}
