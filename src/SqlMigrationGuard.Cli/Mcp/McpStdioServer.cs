using System.Text.Json;
using System.Text.Json.Nodes;
using SqlMigrationGuard.Cli.Formatters;
using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Rules;

namespace SqlMigrationGuard.Cli.Mcp;

/// <summary>
/// Minimal, zero-dependency JSON-RPC 2.0 Model Context Protocol (MCP) stdio server.
/// Allows Claude Code, Cursor, and other MCP-compatible agents to run migration safety checks directly.
/// </summary>
public sealed class McpStdioServer(MigrationAnalyzer analyzer)
{
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public async Task RunAsync(TextReader input, TextWriter output, CancellationToken ct = default)
    {
        while (!ct.IsCancellationRequested)
        {
            var line = await input.ReadLineAsync(ct);
            if (line is null)
                break;

            if (string.IsNullOrWhiteSpace(line))
                continue;

            var response = HandleJsonRpcMessage(line);
            if (response is not null)
            {
                await output.WriteLineAsync(response);
                await output.FlushAsync(ct);
            }
        }
    }

    public string? HandleJsonRpcMessage(string rawJson)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(rawJson);
        }
        catch (JsonException ex)
        {
            return BuildError(null, -32700, $"Parse error: {ex.Message}");
        }

        var id = root?["id"]?.DeepClone();
        var method = root?["method"]?.GetValue<string>();
        var @params = root?["params"];

        if (string.IsNullOrWhiteSpace(method))
            return BuildError(id, -32600, "Invalid Request: missing method.");

        // Notifications have no id and expect no response
        if (method.StartsWith("notifications/", StringComparison.Ordinal))
            return null;

        return method switch
        {
            "initialize" => BuildResult(id, new
            {
                protocolVersion = "2024-11-05",
                capabilities = new { tools = new { } },
                serverInfo = new { name = "SqlMigrationGuard", version = "1.0.0" }
            }),
            "ping" => BuildResult(id, new { }),
            "tools/list" => BuildResult(id, new { tools = GetToolDefinitions() }),
            "tools/call" => HandleToolCall(id, @params),
            _ => BuildError(id, -32601, $"Method not found: {method}")
        };
    }

    private string HandleToolCall(JsonNode? id, JsonNode? @params)
    {
        var toolName = @params?["name"]?.GetValue<string>();
        var args = @params?["arguments"];

        try
        {
            string textResult = toolName switch
            {
                "scan_migration_path" => RunScanPath(args),
                "analyze_migration_snippet" => RunAnalyzeSnippet(args),
                "list_safety_rules" => RunListRules(),
                _ => throw new ArgumentException($"Unknown tool: {toolName}")
            };

            return BuildResult(id, new
            {
                content = new[]
                {
                    new { type = "text", text = textResult }
                }
            });
        }
        catch (Exception ex)
        {
            return BuildResult(id, new
            {
                isError = true,
                content = new[]
                {
                    new { type = "text", text = $"Error executing {toolName}: {ex.Message}" }
                }
            });
        }
    }

    private string RunScanPath(JsonNode? args)
    {
        var path = args?["path"]?.GetValue<string>()
            ?? throw new ArgumentException("Required argument 'path' is missing.");
        var format = args?["format"]?.GetValue<string>() ?? "markdown";

        var report = analyzer.AnalyzePath(path);
        return ReportFormatter.Format(report, format);
    }

    private string RunAnalyzeSnippet(JsonNode? args)
    {
        var code = args?["code"]?.GetValue<string>()
            ?? throw new ArgumentException("Required argument 'code' is missing.");
        var kindStr = args?["kind"]?.GetValue<string>() ?? "efcore";
        var kind = kindStr.Equals("sql", StringComparison.OrdinalIgnoreCase)
            ? MigrationFileKind.TSqlScript
            : MigrationFileKind.EfCoreMigration;

        var findings = analyzer.AnalyzeContent(kind == MigrationFileKind.TSqlScript ? "snippet.sql" : "SnippetMigration.cs", code, kind);
        var report = new AnalysisReport(["snippet"], findings);
        return ReportFormatter.Format(report, "markdown");
    }

    private static string RunListRules() =>
        JsonSerializer.Serialize(RuleCatalog.All.Select(r => r.Metadata), new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

    private static object[] GetToolDefinitions() =>
    [
        new
        {
            name = "scan_migration_path",
            description = "Scans a file or directory of EF Core (.cs) and T-SQL (.sql) migrations for production SQL Server hazards.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    path = new { type = "string", description = "File or directory path to scan." },
                    format = new { type = "string", description = "Output format: markdown, text, json, or sarif (default: markdown)." }
                },
                required = new[] { "path" }
            }
        },
        new
        {
            name = "analyze_migration_snippet",
            description = "Analyzes a raw EF Core C# migration or T-SQL snippet for destructive or locking SQL Server hazards.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    code = new { type = "string", description = "Raw EF Core migration C# code or T-SQL script." },
                    kind = new { type = "string", description = "Snippet type: 'efcore' or 'sql' (default: efcore)." }
                },
                required = new[] { "code" }
            }
        },
        new
        {
            name = "list_safety_rules",
            description = "Lists all built-in SqlMigrationGuard safety rules (SMG001-SMG008) with severities and remediation guidance.",
            inputSchema = new { type = "object", properties = new { } }
        }
    ];

    private static string BuildResult(JsonNode? id, object result)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = JsonSerializer.SerializeToNode(result, CompactJson)
        };
        return envelope.ToJsonString();
    }

    private static string BuildError(JsonNode? id, int code, string message)
    {
        var envelope = new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new JsonObject
            {
                ["code"] = code,
                ["message"] = message
            }
        };
        return envelope.ToJsonString();
    }
}
