using System.Text.Json;
using SqlMigrationGuard.Cli.Formatters;
using SqlMigrationGuard.Cli.Mcp;
using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Tests;

public sealed class FormatterAndMcpTests
{
    [Fact]
    public void ReportFormatter_SarifAndMarkdown_EmitValidStructuredOutput()
    {
        var analyzer = new MigrationAnalyzer();
        var findings = analyzer.AnalyzeContent("001.sql", "DROP TABLE dbo.Users;", MigrationFileKind.TSqlScript);
        var report = new AnalysisReport(["001.sql"], findings);

        var sarif = ReportFormatter.Format(report, "sarif");
        using var doc = JsonDocument.Parse(sarif);
        Assert.Equal("2.1.0", doc.RootElement.GetProperty("version").GetString());
        Assert.Equal("SMG001", doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("ruleId").GetString());

        var md = ReportFormatter.Format(report, "markdown");
        Assert.Contains("## SqlMigrationGuard Report", md);
        Assert.Contains("`SMG001`", md);
    }

    [Fact]
    public void McpStdioServer_InitializeListAndCallTool_WorkOverJsonRpc()
    {
        var server = new McpStdioServer(new MigrationAnalyzer());

        var initResp = server.HandleJsonRpcMessage("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
        Assert.NotNull(initResp);
        Assert.Contains("SqlMigrationGuard", initResp);

        var listResp = server.HandleJsonRpcMessage("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
        Assert.NotNull(listResp);
        Assert.Contains("analyze_migration_snippet", listResp);

        var callResp = server.HandleJsonRpcMessage("""
            {"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"analyze_migration_snippet","arguments":{"kind":"sql","code":"TRUNCATE TABLE dbo.AuditLog;"}}}
            """);
        Assert.NotNull(callResp);
        Assert.Contains("SMG003", callResp);
    }
}
