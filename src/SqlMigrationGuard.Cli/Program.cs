using SqlMigrationGuard.Cli.Formatters;
using SqlMigrationGuard.Cli.Mcp;
using SqlMigrationGuard.Core.Analyzers;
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
    Console.WriteLine("SqlMigrationGuard 1.0.0");
    return 0;
}

var command = args[0].ToLowerInvariant();

switch (command)
{
    case "rules":
        Console.WriteLine("SqlMigrationGuard Safety Rules:");
        Console.WriteLine();
        foreach (var rule in RuleCatalog.All)
        {
            var m = rule.Metadata;
            Console.WriteLine($"{m.Id} [{m.DefaultSeverity}] {m.Title}");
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
        // Allow shorthand `sqlguard <path>`
        return RunScan(args, analyzer);
}

static int RunScan(string[] scanArgs, MigrationAnalyzer analyzer)
{
    if (scanArgs.Length == 0)
    {
        Console.Error.WriteLine("Error: Missing target path. Usage: sqlguard scan <path> [--format text|json|markdown|sarif] [--fail-on error|warning|none]");
        return 2;
    }

    var targetPath = scanArgs[0];
    var format = "text";
    var failOn = "error";
    string? outputFile = null;

    for (var i = 1; i < scanArgs.Length; i++)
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
        }
    }

    try
    {
        var report = analyzer.AnalyzePath(targetPath);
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
        SqlMigrationGuard — Production SQL Server & EF Core Migration Safety CLI + MCP Server

        Usage:
          sqlguard scan <path> [options]   Scan a file or folder of EF Core (.cs) and T-SQL (.sql) migrations
          sqlguard rules                   List all built-in safety rules (SMG001-SMG008)
          sqlguard mcp                     Start the JSON-RPC 2.0 stdio MCP server for AI coding agents

        Options for scan:
          -f, --format <fmt>               Output format: text, json, markdown, sarif (default: text)
          --fail-on <level>                Exit code 1 threshold: error, warning, none (default: error)
          -o, --output <file>              Write report to file instead of stdout
        """);
}
