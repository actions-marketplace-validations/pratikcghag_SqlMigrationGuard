using SqlMigrationGuard.Cli.Mcp;
using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Configuration;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Tests;

public sealed class V11FeaturesTests
{
    private readonly MigrationAnalyzer _analyzer = new();

    [Fact]
    public void CommentStripping_IgnoresCommentedOutDropTableAndDropColumn()
    {
        const string sql = """
            -- DROP TABLE dbo.NeverExecuted;
            /*
               TRUNCATE TABLE dbo.AlsoCommented;
               DELETE FROM dbo.Users;
            */
            SELECT 1;
            """;

        var findings = _analyzer.AnalyzeContent("comments_only.sql", sql, MigrationFileKind.TSqlScript);
        Assert.Empty(findings);
    }

    [Fact]
    public void PostgresDialect_FlagsIndexWithoutConcurrentlyAndAllowsConcurrently()
    {
        const string sql = """
            CREATE INDEX idx_orders_created ON orders (created_at);
            CREATE INDEX CONCURRENTLY idx_orders_status ON orders (status);
            """;

        var pgConfig = new SqlGuardConfig { Dialect = DatabaseDialect.PostgreSql };
        var findings = _analyzer.AnalyzeContent("001_pg.sql", sql, MigrationFileKind.TSqlScript, pgConfig);

        var finding = Assert.Single(findings);
        Assert.Equal("SMG009", finding.RuleId);
        Assert.Equal(1, finding.LineNumber);
    }

    [Fact]
    public void TSql_NewRules_DetectUnboundedDeleteNoCheckDynamicSqlAndMissingXactAbort()
    {
        const string sql = """
            BEGIN TRANSACTION;
            ALTER TABLE dbo.Orders ADD CONSTRAINT CK_Orders_Total CHECK (Total >= 0);
            ALTER TABLE dbo.Orders ADD CONSTRAINT FK_Orders_Safe WITH NOCHECK FOREIGN KEY (CustomerId) REFERENCES dbo.Customers(Id);
            DELETE FROM dbo.TempArchive;
            DELETE FROM dbo.AuditLog WHERE CreatedAt < '2020-01-01';
            EXEC sp_executesql N'ALTER TABLE dbo.Orders ADD Foo INT';
            COMMIT TRANSACTION;
            """;

        var sqlConfig = new SqlGuardConfig { Dialect = DatabaseDialect.SqlServer };
        var findings = _analyzer.AnalyzeContent("002_tsql.sql", sql, MigrationFileKind.TSqlScript, sqlConfig);

        Assert.Contains(findings, f => f.RuleId == "SMG010" && f.Severity == Severity.Error);
        Assert.Single(findings, f => f.RuleId == "SMG010"); // Filtered DELETE with WHERE not flagged
        Assert.Contains(findings, f => f.RuleId == "SMG011");
        Assert.Single(findings, f => f.RuleId == "SMG011"); // WITH NOCHECK constraint not flagged
        Assert.Contains(findings, f => f.RuleId == "SMG012");
        Assert.Contains(findings, f => f.RuleId == "SMG013" && f.Severity == Severity.Info);
    }

    [Fact]
    public void SqlGuardConfig_OverridesRuleSeverityAndDisablesRules()
    {
        const string sql = """
            CREATE NONCLUSTERED INDEX IX_Orders_Date ON dbo.Orders (CreatedAtUtc);
            ALTER TABLE dbo.Invoices ALTER COLUMN Amount DECIMAL(18, 4) NOT NULL;
            """;

        var config = new SqlGuardConfig
        {
            Dialect = DatabaseDialect.SqlServer,
            Rules = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["SMG005"] = "error",
                ["SMG006"] = "off"
            }
        };

        var findings = _analyzer.AnalyzeContent("003_cfg.sql", sql, MigrationFileKind.TSqlScript, config);

        var finding = Assert.Single(findings);
        Assert.Equal("SMG005", finding.RuleId);
        Assert.Equal(Severity.Error, finding.Severity);
    }

    [Fact]
    public void McpStdioServer_ExposesScanGitDiffAndDialectSupport()
    {
        var server = new McpStdioServer(_analyzer);

        var listResp = server.HandleJsonRpcMessage("""{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""");
        Assert.NotNull(listResp);
        Assert.Contains("scan_git_diff", listResp);

        var callResp = server.HandleJsonRpcMessage("""
            {"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"analyze_migration_snippet","arguments":{"kind":"sql","dialect":"postgresql","code":"CREATE INDEX idx_a ON items(a);"}}}
            """);
        Assert.NotNull(callResp);
        Assert.Contains("SMG009", callResp);
    }
}
