using System.Text;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Core.Planning;

public sealed record ExpandContractPhase(string Phase, string Goal, string Example);

public sealed record SafeMigrationPlan(
    string RuleId,
    string Title,
    string FilePath,
    int LineNumber,
    string Summary,
    IReadOnlyList<ExpandContractPhase> Phases);

/// <summary>
/// Generates zero-downtime Expand-Backfill-Contract migration plans for detected hazards.
/// </summary>
public static class ExpandContractPlanner
{
    public static IReadOnlyList<SafeMigrationPlan> BuildPlans(AnalysisReport report)
    {
        var plans = new List<SafeMigrationPlan>();
        foreach (var finding in report.Findings)
        {
            plans.Add(BuildPlanForFinding(finding));
        }
        return plans;
    }

    public static SafeMigrationPlan BuildPlanForFinding(MigrationFinding finding) =>
        finding.RuleId.ToUpperInvariant() switch
        {
            "SMG001" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Drop tables in 3 safe releases so running app pods never hit 'Invalid object name'.",
                [
                    new("1. Expand / Decouple", "Remove all reads/writes to the table in application code and deploy.", "// Remove DbSet<LegacyTable> and all queries; deploy app vN+1"),
                    new("2. Verify & Archive", "Confirm zero reads/writes in telemetry and export an archive backup if needed.", "SELECT * FROM sys.dm_db_index_usage_stats WHERE object_id = OBJECT_ID('dbo.LegacyTable');"),
                    new("3. Contract", "Drop the unused table in a follow-up migration with an explicit suppression.", "-- sqlguard-ignore SMG001: table unused since release vN+1\nDROP TABLE dbo.LegacyTable;")
                ]),

            "SMG002" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Remove column references before dropping so blue/green slots do not fail.",
                [
                    new("1. Decouple Code", "Stop selecting/writing the column in EF Core entities and queries; make it nullable if needed.", "// Remove property from entity + ignore in OnModelCreating; deploy app vN+1"),
                    new("2. Wait for Slot Drain", "Ensure all previous app instances/staging slots are drained.", "// Verify zero references in production logs"),
                    new("3. Contract", "Drop the column in a separate follow-up migration.", "-- sqlguard-ignore SMG002: column unreferenced since vN+1\nALTER TABLE dbo.Orders DROP COLUMN LegacyCol;")
                ]),

            "SMG004" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Add NOT NULL columns safely without failing on populated production tables.",
                [
                    new("1. Expand (Nullable)", "Add the column as nullable (or with an explicit DEFAULT constraint).", "ALTER TABLE dbo.Orders ADD TenantId UNIQUEIDENTIFIER NULL;"),
                    new("2. Backfill & Dual-Write", "Deploy app writing the column for new rows, then backfill existing rows in batches.", "WHILE 1 = 1 BEGIN UPDATE TOP (5000) dbo.Orders SET TenantId = ... WHERE TenantId IS NULL; IF @@ROWCOUNT = 0 BREAK; END"),
                    new("3. Contract (NOT NULL)", "Validate with WITH NOCHECK / CHECK CONSTRAINT or alter to NOT NULL.", "ALTER TABLE dbo.Orders ALTER COLUMN TenantId UNIQUEIDENTIFIER NOT NULL;")
                ]),

            "SMG005" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Build SQL Server indexes online to avoid blocking concurrent writes.",
                [
                    new("1. Online Index Build", "Add WITH (ONLINE = ON) and SET LOCK_TIMEOUT to prevent write blocking.", "SET LOCK_TIMEOUT 5000;\nCREATE NONCLUSTERED INDEX IX_Orders_CustomerId ON dbo.Orders (CustomerId) WITH (ONLINE = ON);")
                ]),

            "SMG006" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Avoid full-table Sch-M locks on type-narrowing or type-changing ALTER COLUMN.",
                [
                    new("1. Expand (Shadow Column)", "Add a new nullable column with the target data type.", "ALTER TABLE dbo.Invoices ADD AmountDecimal DECIMAL(18,4) NULL;"),
                    new("2. Dual-Write & Backfill", "Deploy a version that writes both columns and still reads the old one. When nothing older is running, copy the rows that differ, in batches. Looking only for NULL misses rows an older version changed later.", "UPDATE TOP (5000) dbo.Invoices SET AmountDecimal = CAST(Amount AS DECIMAL(18,4))\nWHERE EXISTS (SELECT CAST(Amount AS DECIMAL(18,4)) EXCEPT SELECT AmountDecimal);"),
                    new("3. Cutover & Contract", "Read the new column but keep writing both, and deploy. Stop using the old column in the next release, then drop it in the one after.", "-- Switch reads to AmountDecimal, then drop Amount once no running version uses it")
                ]),

            "SMG008" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Replace in-place renames with Expand-Contract so old and new pods coexist.",
                [
                    new("1. Expand", "Add the new column/table alongside the old one.", "ALTER TABLE dbo.Users ADD DisplayName NVARCHAR(200) NULL;"),
                    new("2. Dual-Write & Backfill", "Deploy a version that writes both and still reads the old one. When nothing older is running, copy the rows that differ, in batches. Looking only for NULL misses rows an older version changed later.", "UPDATE TOP (5000) dbo.Users SET DisplayName = FullName\nWHERE EXISTS (SELECT FullName EXCEPT SELECT DisplayName);"),
                    new("3. Contract", "Read the new one but keep writing both, and deploy. Stop using the old one in the next release, then drop it in the one after.", "-- sqlguard-ignore SMG002: replaced by DisplayName\nALTER TABLE dbo.Users DROP COLUMN FullName;")
                ]),

            "SMG009" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Build PostgreSQL indexes concurrently outside a transaction block.",
                [
                    new("1. Concurrent Index", "Use CREATE INDEX CONCURRENTLY (with suppressTransaction: true in EF Core).", "CREATE INDEX CONCURRENTLY IF NOT EXISTS ix_orders_customer_id ON orders (customer_id);")
                ]),

            "SMG011" => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                "Decouple constraint creation from full-table validation in SQL Server.",
                [
                    new("1. Add WITH NOCHECK", "Add the constraint without scanning existing rows (brief metadata lock only).", "ALTER TABLE dbo.Orders WITH NOCHECK ADD CONSTRAINT FK_Orders_Customers FOREIGN KEY (CustomerId) REFERENCES dbo.Customers(Id);"),
                    new("2. Validate Separately", "Enable trusted validation in a follow-up step.", "ALTER TABLE dbo.Orders WITH CHECK CHECK CONSTRAINT FK_Orders_Customers;")
                ]),

            _ => new(finding.RuleId, finding.Title, finding.FilePath, finding.LineNumber,
                finding.Message,
                [
                    new("1. Remediate", finding.Remediation, finding.CodeSnippet)
                ])
        };

    public static string FormatPlansMarkdown(IReadOnlyList<SafeMigrationPlan> plans)
    {
        if (plans.Count == 0)
            return "## SqlMigrationGuard Expand-Contract Plan\n\nNo hazards detected, the migration is safe to deploy as-is.\n";

        var sb = new StringBuilder();
        sb.AppendLine("## SqlMigrationGuard Expand-Contract Plan");
        sb.AppendLine();
        sb.AppendLine($"Generated **{plans.Count}** zero-downtime remediation plan(s):");
        sb.AppendLine();

        foreach (var plan in plans)
        {
            var file = Path.GetFileName(plan.FilePath);
            sb.AppendLine($"### `{plan.RuleId}`: {plan.Title} (`{file}:{plan.LineNumber}`)");
            sb.AppendLine(plan.Summary);
            sb.AppendLine();
            foreach (var phase in plan.Phases)
            {
                sb.AppendLine($"- **{phase.Phase}:** {phase.Goal}");
                if (!string.IsNullOrWhiteSpace(phase.Example))
                {
                    sb.AppendLine("  ```sql");
                    foreach (var line in phase.Example.Split('\n'))
                        sb.AppendLine($"  {line}");
                    sb.AppendLine("  ```");
                }
            }
            sb.AppendLine();
        }

        return sb.ToString();
    }
}
