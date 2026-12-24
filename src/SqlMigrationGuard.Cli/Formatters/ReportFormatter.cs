using System.Net;
using System.Text;
using System.Text.Json;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Planning;
using SqlMigrationGuard.Core.Rules;

namespace SqlMigrationGuard.Cli.Formatters;

public static class ReportFormatter
{
    public const string StickyCommentMarker = "<!-- sqlmigrationguard-sticky-comment -->";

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
            "pr-comment" or "sticky" => FormatStickyPrComment(report),
            "sarif" => FormatSarif(report),
            "html" => FormatHtml(report),
            _ => FormatText(report)
        };

    public static string FormatText(AnalysisReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"SqlMigrationGuard: Scanned {report.ScannedFiles.Count} migration file(s)");
        var baselineNote = report.SuppressedByBaselineCount > 0
            ? $" ({report.SuppressedByBaselineCount} historical finding(s) suppressed by baseline)"
            : string.Empty;
        sb.AppendLine($"Summary: {report.ErrorCount} error(s), {report.WarningCount} warning(s), {report.InfoCount} info{baselineNote}");
        sb.AppendLine();

        if (report.Findings.Count == 0)
        {
            sb.AppendLine("PASS: No SQL Server / EF Core migration hazards detected.");
            return sb.ToString();
        }

        foreach (var f in report.Findings)
        {
            var tag = f.Severity.ToString().ToUpperInvariant();
            sb.AppendLine($"[{tag}] {f.RuleId}: {f.Title}");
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
                suppressedByBaseline = report.SuppressedByBaselineCount,
                total = report.Findings.Count
            },
            findings = report.Findings.Select(f => new
            {
                ruleId = f.RuleId,
                severity = f.Severity.ToString().ToLowerInvariant(),
                filePath = f.FilePath,
                lineNumber = f.LineNumber,
                targetTable = f.TargetTable,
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
        var baselineNote = report.SuppressedByBaselineCount > 0
            ? $" _({report.SuppressedByBaselineCount} historical finding(s) suppressed by baseline)_"
            : string.Empty;
        sb.AppendLine($"Scanned **{report.ScannedFiles.Count}** file(s): **{report.ErrorCount} error(s)**, **{report.WarningCount} warning(s)**.{baselineNote}");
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

    public static string FormatStickyPrComment(AnalysisReport report)
    {
        var sb = new StringBuilder();
        sb.AppendLine(StickyCommentMarker);

        var statusBadge = report.ErrorCount > 0
            ? "❌ **Action Required**"
            : report.WarningCount > 0
                ? "⚠️ **Review Recommended**"
                : "✅ **Safe to Deploy**";

        sb.AppendLine($"## SqlMigrationGuard: {statusBadge}");
        sb.AppendLine();
        var baselineNote = report.SuppressedByBaselineCount > 0
            ? $" · **{report.SuppressedByBaselineCount}** baselined"
            : string.Empty;
        sb.AppendLine($"Scanned **{report.ScannedFiles.Count}** migration file(s): **{report.ErrorCount}** error(s), **{report.WarningCount}** warning(s), **{report.InfoCount}** info{baselineNote}.");
        sb.AppendLine();

        if (report.Findings.Count == 0)
        {
            sb.AppendLine("No destructive DDL, offline index locks, or zero-downtime hazards detected in this pull request.");
            return sb.ToString();
        }

        sb.AppendLine("| Severity | Rule | Location | Issue | Remediation |");
        sb.AppendLine("| :--- | :--- | :--- | :--- | :--- |");

        foreach (var f in report.Findings)
        {
            var file = Path.GetFileName(f.FilePath);
            var ruleLink = $"[`{f.RuleId}`](https://pratikcghag.github.io/SqlMigrationGuard/#{f.RuleId})";
            sb.AppendLine($"| **{f.Severity}** | {ruleLink} | `{file}:{f.LineNumber}` | {EscapePipe(f.Message)} | {EscapePipe(f.Remediation)} |");
        }

        var plans = ExpandContractPlanner.BuildPlans(report);
        if (plans.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("<details>");
            sb.AppendLine($"<summary><strong>Zero-Downtime Expand-Contract Remediation Plan ({plans.Count} item(s))</strong></summary>");
            sb.AppendLine();
            sb.Append(ExpandContractPlanner.FormatPlansMarkdown(plans));
            sb.AppendLine("</details>");
        }

        return sb.ToString();
    }

    public static string FormatSarif(AnalysisReport report)
    {
        // A dictionary, because "$schema" cannot be a C# property name. GitHub rejects a report with "schema".
        var sarif = new Dictionary<string, object>
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new[]
            {
                new
                {
                    tool = new
                    {
                        driver = new
                        {
                            name = "SqlMigrationGuard",
                            version = "4.1.4",
                            informationUri = "https://pratikcghag.github.io/SqlMigrationGuard/",
                            rules = RuleCatalog.All.Select(r => new
                            {
                                id = r.Metadata.Id,
                                name = r.Metadata.Title,
                                shortDescription = new { text = r.Metadata.Title },
                                fullDescription = new { text = r.Metadata.Description },
                                helpUri = $"https://pratikcghag.github.io/SqlMigrationGuard/#{r.Metadata.Id}",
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
                                    artifactLocation = new { uri = ToSarifUri(f.FilePath) },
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

    /// <summary>GitHub matches a finding to a file by its path from the root of the repository.</summary>
    private static string ToSarifUri(string filePath)
    {
        var full = Path.GetFullPath(filePath);
        var root = Path.GetDirectoryName(full);
        while (root is not null && !Path.Exists(Path.Combine(root, ".git")))
            root = Path.GetDirectoryName(root);

        var relative = Path.GetRelativePath(root ?? Directory.GetCurrentDirectory(), full).Replace('\\', '/');
        return Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal)
            ? new Uri(full).AbsoluteUri
            : string.Join('/', relative.Split('/').Select(Uri.EscapeDataString));
    }

    public static string FormatHtml(AnalysisReport report)
    {
        var riskScore = Math.Min(100, report.ErrorCount * 25 + report.WarningCount * 10 + report.InfoCount * 2);
        var riskLabel = riskScore >= 50 ? "HIGH RISK" : riskScore > 0 ? "MEDIUM RISK" : "SAFE TO DEPLOY";
        var riskColor = riskScore >= 50 ? "#ef4444" : riskScore > 0 ? "#f59e0b" : "#22c55e";

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        sb.AppendLine("<title>SqlMigrationGuard v4.1.4 Risk Report</title>");
        sb.AppendLine("<style>body{font-family:system-ui,-apple-system,sans-serif;background:#0b1120;color:#e2e8f0;margin:0;padding:32px;line-height:1.5} .wrap{max-width:1040px;margin:0 auto} .cards{display:grid;grid-template-columns:repeat(4,1fr);gap:16px;margin:24px 0} .card{background:#111827;border:1px solid #1f2937;border-radius:12px;padding:18px} .num{font-size:28px;font-weight:700} .badge{display:inline-block;padding:2px 8px;border-radius:999px;font-size:12px;font-weight:700} .err{background:#7f1d1d;color:#fecaca} .warn{background:#78350f;color:#fde68a} .info{background:#1e3a8a;color:#bfdbfe} .item{background:#111827;border:1px solid #1f2937;border-radius:12px;padding:18px;margin-bottom:14px} pre{background:#020617;border:1px solid #1e293b;border-radius:8px;padding:12px;overflow-x:auto;font-size:13px} details{margin-top:10px} summary{cursor:pointer;color:#38bdf8;font-weight:600}</style></head><body><div class=\"wrap\">");
        sb.AppendLine($"<h1>SqlMigrationGuard v4.1.4 Report <span class=\"badge\" style=\"background:{riskColor};color:#0b1120;margin-left:8px\">{riskLabel} ({riskScore}/100)</span></h1>");
        sb.AppendLine($"<div class=\"cards\"><div class=\"card\"><div>Scanned Files</div><div class=\"num\">{report.ScannedFiles.Count}</div></div><div class=\"card\"><div>Errors</div><div class=\"num\" style=\"color:#f87171\">{report.ErrorCount}</div></div><div class=\"card\"><div>Warnings</div><div class=\"num\" style=\"color:#fbbf24\">{report.WarningCount}</div></div><div class=\"card\"><div>Info</div><div class=\"num\" style=\"color:#60a5fa\">{report.InfoCount}</div></div></div>");

        if (report.Findings.Count == 0)
        {
            sb.AppendLine("<div class=\"item\" style=\"border-color:#22c55e\"><strong>PASS:</strong> No SQL Server, PostgreSQL, or EF Core migration hazards detected.</div>");
        }
        else
        {
            foreach (var f in report.Findings)
            {
                var cls = f.Severity == Severity.Error ? "err" : f.Severity == Severity.Warning ? "warn" : "info";
                var plan = ExpandContractPlanner.BuildPlanForFinding(f);
                sb.AppendLine("<div class=\"item\">");
                sb.AppendLine($"<div><span class=\"badge {cls}\">{f.Severity.ToString().ToUpperInvariant()}</span> <strong>{WebUtility.HtmlEncode(f.RuleId)}</strong>: {WebUtility.HtmlEncode(f.Title)}</div>");
                sb.AppendLine($"<div style=\"color:#94a3b8;font-size:13px;margin-top:4px\">{WebUtility.HtmlEncode(f.FilePath)}:{f.LineNumber}</div>");
                sb.AppendLine($"<p>{WebUtility.HtmlEncode(f.Message)}</p>");
                if (!string.IsNullOrWhiteSpace(f.CodeSnippet))
                    sb.AppendLine($"<pre><code>{WebUtility.HtmlEncode(f.CodeSnippet)}</code></pre>");
                sb.AppendLine("<details><summary>Zero-Downtime Expand-Contract Plan</summary>");
                foreach (var phase in plan.Phases)
                {
                    sb.AppendLine($"<p><strong>{WebUtility.HtmlEncode(phase.Phase)}:</strong> {WebUtility.HtmlEncode(phase.Goal)}</p>");
                    if (!string.IsNullOrWhiteSpace(phase.Example))
                        sb.AppendLine($"<pre><code>{WebUtility.HtmlEncode(phase.Example)}</code></pre>");
                }
                sb.AppendLine("</details></div>");
            }
        }

        sb.AppendLine("</div></body></html>");
        return sb.ToString();
    }

    private static string EscapePipe(string input) => input.Replace("|", "\\|");
}
