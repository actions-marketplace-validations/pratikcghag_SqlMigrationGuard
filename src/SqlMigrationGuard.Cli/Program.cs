using SqlMigrationGuard.Cli.Formatters;
using SqlMigrationGuard.Cli.Mcp;
using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Configuration;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Rules;

var analyzer = new MigrationAnalyzer();

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

if (args[0] is "-v" or "--version")
{
    Console.WriteLine("SqlMigrationGuard 1.1.0");
    return 0;
}

var command = args[0].ToLowerInvariant();

switch (command)
{
    case "rules":
        Console.WriteLine($"SqlMigrationGuard Safety Rules ({RuleCatalog.All.Count} built-in):");
        Console.WriteLine();
        foreach (var rule in RuleCatalog.All)
        {
            var m = rule.Metadata;
            Console.WriteLine($"{m.Id} [{m.DefaultSeverity}] ({rule.SupportedDialect}) {m.Title}");
            Console.WriteLine($"  {m.Description}");
            Console.WriteLine($"  Remediation: {m.Remediation}");
            Console.WriteLine();
        }
        return 0;

    case "mcp":
        var mcpServer = new McpStdioServer(analyzer);
        await mcpServer.RunAsync(Console.In, Console.Out);
        return 0;

    case "scan":
        return RunScan(args[1..], analyzer);

    default:
        return RunScan(args, analyzer);
}

static int RunScan(string[] scanArgs, MigrationAnalyzer analyzer)
{
    if (scanArgs.Length == 0)
    {
        Console.Error.WriteLine("Error: Missing target path. Usage: sqlguard scan <path> [--diff-base <ref>] [--config <file>] [--dialect all|sqlserver|postgresql] [--format text|json|markdown|sarif] [--fail-on error|warning|none]");
        return 2;
    }

    var targetPath = ".";
    var startIdx = 0;
    if (!scanArgs[0].StartsWith('-'))
    {
        targetPath = scanArgs[0];
        startIdx = 1;
    }

    var format = "text";
    var failOn = "error";
    string? outputFile = null;
    string? diffBase = null;
    string? configPath = null;
    string? dialectOverride = null;

    for (var i = startIdx; i < scanArgs.Length; i++)
    {
        switch (scanArgs[i])
        {
            case "--format" or "-f" when i + 1 < scanArgs.Length:
                format = scanArgs[++i];
                break;
            case "--fail-on" when i + 1 < scanArgs.Length:
                failOn = scanArgs[++i];
                break;
            case "--output" or "-o" when i + 1 < scanArgs.Length:
                outputFile = scanArgs[++i];
                break;
            case "--diff-base" when i + 1 < scanArgs.Length:
                diffBase = scanArgs[++i];
                break;
            case "--config" or "-c" when i + 1 < scanArgs.Length:
                configPath = scanArgs[++i];
                break;
            case "--dialect" or "-d" when i + 1 < scanArgs.Length:
                dialectOverride = scanArgs[++i];
                break;
        }
    }

    try
    {
        var config = SqlGuardConfig.DiscoverOrDefault(targetPath, configPath);
        if (!string.IsNullOrWhiteSpace(dialectOverride))
        {
            config = new SqlGuardConfig
            {
                Dialect = dialectOverride.ToLowerInvariant() switch
                {
                    "sqlserver" or "tsql" or "mssql" => DatabaseDialect.SqlServer,
                    "postgresql" or "postgres" or "pg" => DatabaseDialect.PostgreSql,
                    _ => DatabaseDialect.All
                },
                ExcludePaths = config.ExcludePaths,
                Rules = config.Rules
            };
        }

        var report = !string.IsNullOrWhiteSpace(diffBase)
            ? analyzer.AnalyzeGitDiff(targetPath, diffBase, config)
            : analyzer.AnalyzePath(targetPath, config);

        var formatted = ReportFormatter.Format(report, format);

        if (!string.IsNullOrWhiteSpace(outputFile))
        {
            File.WriteAllText(outputFile, formatted);
        }
        else
        {
            Console.Write(formatted);
        }

        if (failOn.Equals("none", StringComparison.OrdinalIgnoreCase))
            return 0;

        var threshold = failOn.Equals("warning", StringComparison.OrdinalIgnoreCase)
            ? Severity.Warning
            : Severity.Error;

        return report.ShouldFail(threshold) ? 1 : 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Error: {ex.Message}");
        return 2;
    }
}

static void PrintHelp()
{
    Console.WriteLine("""
        SqlMigrationGuard 1.1.0 — SQL Server, PostgreSQL & EF Core Migration Safety CLI + MCP Server

        Usage:
          sqlguard scan <path> [options]   Scan EF Core (.cs) and SQL (.sql) migrations
          sqlguard rules                   List all 13 built-in safety rules (SMG001-SMG013)
          sqlguard mcp                     Start the JSON-RPC 2.0 stdio MCP server for AI coding agents

        Options for scan:
          --diff-base <git-ref>            Scan only newly added/modified migrations vs <git-ref> (e.g. origin/main)
          -c, --config <file>              Path to .sqlguard.json config file (auto-discovered by default)
          -d, --dialect <dialect>          Filter rules by dialect: all, sqlserver, postgresql (default: all)
          -f, --format <fmt>               Output format: text, json, markdown, sarif (default: text)
          --fail-on <level>                Exit code 1 threshold: error, warning, none (default: error)
          -o, --output <file>              Write report to file instead of stdout
        """);
}
