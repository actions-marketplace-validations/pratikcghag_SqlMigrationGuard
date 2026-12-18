using System.Text;
using System.Text.Json;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Rules;

namespace SqlMigrationGuard.Cli.Formatters;

public static class ReportFormatter
{
    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string Format(AnalysisReport report, string format) =>
        format.ToLowerInvariant() switch
        {
            "json" => FormatJson(report),
            "markdown" or "md" => FormatMarkdown(report),
            "sarif" => FormatSarif(report),
            _ => FormatText(report)
        };

    public static string FormatText(AnalysisReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"SqlMigrationGuard — Scanned {report.ScannedFiles.Count} migration file(s)");
        sb.AppendLine($"Summary: {report.ErrorCount} error(s), {report.WarningCount} warning(s), {report.InfoCount} info");
        sb.AppendLine();

        if (report.Findings.Count == 0)
        {
            sb.AppendLine("PASS: No SQL Server / EF Core migration hazards detected.");
            return sb.ToString();
        }

        foreach (var f in report.Findings)
        {
            var tag = f.Severity.ToString().ToUpperInvariant();
            sb.AppendLine($"[{tag}] {f.RuleId} — {f.Title}");
            sb.AppendLine($"  Location:    {f.FilePath}:{f.LineNumber}");
            if (!string.IsNullOrWhiteSpace(f.CodeSnippet))
                sb.AppendLine($"  Snippet:     {f.CodeSnippet}");
            sb.AppendLine($"  Detail:      {f.Message}");
            sb.AppendLine($"  Remediation: {f.Remediation}");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static string FormatJson(AnalysisReport report) =>
        JsonSerializer.Serialize(new
        {
            scannedFiles = report.ScannedFiles,
            summary = new
            {
                errors = report.ErrorCount,
                warnings = report.WarningCount,
                info = report.InfoCount,
                total = report.Findings.Count
            },
            findings = report.Findings.Select(f => new
            {
                ruleId = f.RuleId,
                severity = f.Severity.ToString().ToLowerInvariant(),
                filePath = f.FilePath,
                lineNumber = f.LineNumber,
                title = f.Title,
                message = f.Message,
                remediation = f.Remediation,
                codeSnippet = f.CodeSnippet
            })
        }, PrettyJson);

    public static string FormatMarkdown(AnalysisReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine("## SqlMigrationGuard Report");
        sb.AppendLine();
        sb.AppendLine($"Scanned **{report.ScannedFiles.Count}** file(s) — **{report.ErrorCount} error(s)**, **{report.WarningCount} warning(s)**.");
        sb.AppendLine();

        if (report.Findings.Count == 0)
        {
            sb.AppendLine("No migration safety hazards detected.");
            return sb.ToString();
        }

        sb.AppendLine("| Severity | Rule | Location | Issue | Remediation |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- |");

        foreach (var f in report.Findings)
        {
            var file = Path.GetFileName(f.FilePath);
            sb.AppendLine($"| **{f.Severity}** | `{f.RuleId}` | `{file}:{f.LineNumber}` | {EscapePipe(f.Message)} | {EscapePipe(f.Remediation)} |");
        }

        return sb.ToString();
    }

    public static string FormatSarif(AnalysisReport report)
    {
        var sarif = new
        {
            version = "2.1.0",
            schema = "https://json.schemastore.org/sarif-2.1.0.json",
            runs = new[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = "SqlMigrationGuard",
                            version = "1.0.0",
                            informationUri = "https://github.com/pratikghag1089/SqlMigrationGuard",
                            rules = RuleCatalog.All.Select(r => new
                            {
                                id = r.Metadata.Id,
                                name = r.Metadata.Title,
                                shortDescription = new { text = r.Metadata.Title },
                                fullDescription = new { text = r.Metadata.Description },
                                help = new { text = r.Metadata.Remediation }
                            })
                        }
                    },
                    results = report.Findings.Select(f => new
                    {
                        ruleId = f.RuleId,
                        level = f.Severity switch
                        {
                            Severity.Error => "error",
                            Severity.Warning => "warning",
                            _ => "note"
                        },
                        message = new { text = $"{f.Message} Remediation: {f.Remediation}" },
                        locations = new[]
                        {
                            new
                            {
                                physicalLocation = new
                                {
                                    artifactLocation = new { uri = f.FilePath.Replace('\\', '/') },
                                    region = new { startLine = f.LineNumber }
                                }
                            }
                        }
                    })
                }
            }
        };

        return JsonSerializer.Serialize(sarif, PrettyJson);
    }

    private static string EscapePipe(string input) => input.Replace("|", "\\|");
}
