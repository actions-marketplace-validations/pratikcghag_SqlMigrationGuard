using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Tests;

public sealed class RuleAnalyzerTests
{
    private readonly MigrationAnalyzer _analyzer = new();

    [Fact]
    public void EfCore_DetectsDropTableDropColumnAndNotNullWithoutDefault_IgnoresDownMethod()
    {
        const string code = """
            using Microsoft.EntityFrameworkCore.Migrations;

            public partial class RiskyMigration : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.DropTable(name: "LegacyLogs");
                    migrationBuilder.DropColumn(name: "OldCode", table: "Orders");
                    migrationBuilder.AddColumn<string>(
                        name: "TenantId",
                        table: "Orders",
                        nullable: false);
                    migrationBuilder.RenameColumn(name: "Amt", table: "Orders", newName: "Amount");
                }

                protected override void Down(MigrationBuilder migrationBuilder)
                {
                    // Down() rollbacks should NOT trigger forward-migration errors
                    migrationBuilder.DropTable(name: "NewTable");
                }
            }
            """;

        var findings = _analyzer.AnalyzeContent("RiskyMigration.cs", code, MigrationFileKind.EfCoreMigration);

        Assert.Contains(findings, f => f.RuleId == "SMG001" && f.Severity == Severity.Error);
        Assert.Contains(findings, f => f.RuleId == "SMG002" && f.Severity == Severity.Error);
        Assert.Contains(findings, f => f.RuleId == "SMG004" && f.Severity == Severity.Error);
        Assert.Contains(findings, f => f.RuleId == "SMG008" && f.Severity == Severity.Warning);
        Assert.Single(findings, f => f.RuleId == "SMG001"); // Down() was ignored
    }

    [Fact]
    public void EfCore_SafeAddColumnWithDefaultAndIndexedForeignKey_ProducesZeroFindings()
    {
        const string code = """
            using Microsoft.EntityFrameworkCore.Migrations;

            public partial class SafeMigration : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.AddColumn<string>(
                        name: "Currency",
                        table: "Invoices",
                        nullable: false,
                        defaultValue: "USD");

                    migrationBuilder.AddForeignKey(
                        name: "FK_Invoices_Customers_CustomerId",
                        table: "Invoices",
                        column: "CustomerId",
                        principalTable: "Customers",
                        principalColumn: "Id");

                    migrationBuilder.CreateIndex(
                        name: "IX_Invoices_CustomerId",
                        table: "Invoices",
                        column: "CustomerId");
                }
            }
            """;

        var findings = _analyzer.AnalyzeContent("SafeMigration.cs", code, MigrationFileKind.EfCoreMigration);
        Assert.Empty(findings);
    }

    [Fact]
    public void EfCore_ForeignKeyWithoutMatchingIndex_FlagsSmg007()
    {
        const string code = """
            using Microsoft.EntityFrameworkCore.Migrations;

            public partial class UnindexedFkMigration : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.AddForeignKey(
                        name: "FK_Orders_AccountId",
                        table: "Orders",
                        column: "AccountId",
                        principalTable: "Accounts",
                        principalColumn: "Id");
                }
            }
            """;

        var findings = _analyzer.AnalyzeContent("UnindexedFkMigration.cs", code, MigrationFileKind.EfCoreMigration);
        var finding = Assert.Single(findings);
        Assert.Equal("SMG007", finding.RuleId);
        Assert.Contains("AccountId", finding.Message);
    }

    [Fact]
    public void TSql_DetectsTruncateOfflineIndexAlterColumnAndRespectsOnlineAndSuppression()
    {
        const string sql = """
            TRUNCATE TABLE dbo.StagingEvents;
            CREATE NONCLUSTERED INDEX IX_Orders_Date ON dbo.Orders (CreatedAtUtc);
            CREATE NONCLUSTERED INDEX IX_Orders_Safe ON dbo.Orders (Status) WITH (ONLINE = ON);
            ALTER TABLE dbo.Invoices ALTER COLUMN Amount DECIMAL(18,4) NOT NULL;
            -- sqlguard-ignore: SMG001
            DROP TABLE dbo.ArchivedTemp;
            """;

        var findings = _analyzer.AnalyzeContent("001_migrate.sql", sql, MigrationFileKind.TSqlScript);

        Assert.Contains(findings, f => f.RuleId == "SMG003");
        Assert.Single(findings, f => f.RuleId == "SMG005"); // Safe ONLINE=ON index not flagged
        Assert.Contains(findings, f => f.RuleId == "SMG006");
        Assert.DoesNotContain(findings, f => f.RuleId == "SMG001"); // Suppressed by inline comment
    }
}
