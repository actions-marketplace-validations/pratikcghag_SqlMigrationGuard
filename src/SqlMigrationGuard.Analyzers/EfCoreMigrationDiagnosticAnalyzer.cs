using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace SqlMigrationGuard.Analyzers;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class EfCoreMigrationDiagnosticAnalyzer : DiagnosticAnalyzer
{
    private const string Category = "MigrationSafety";
    private const string HelpBase = "https://pratikcghag.github.io/SqlMigrationGuard/#";

    public static readonly DiagnosticDescriptor SMG001 = Create("SMG001", "Destructive DROP TABLE detected",
        "{0} Use expand-and-contract: decouple code first, archive data, then drop in a later release.", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor SMG002 = Create("SMG002", "Destructive DROP COLUMN detected",
        "{0} Remove all application references and deploy first, then drop the column in a subsequent migration.", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor SMG003 = Create("SMG003", "TRUNCATE TABLE detected in migration",
        "{0} Avoid TRUNCATE TABLE in automated migrations; use batched DELETE or an operational runbook.", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor SMG004 = Create("SMG004", "Non-nullable column added without default value",
        "{0} Add the column as nullable first, backfill existing rows in batches, then enforce NOT NULL.", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor SMG005 = Create("SMG005", "CREATE INDEX without ONLINE = ON / CONCURRENTLY",
        "{0} Use WITH (ONLINE = ON) or CONCURRENTLY on large tables to avoid write-blocking locks.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG006 = Create("SMG006", "ALTER COLUMN lock / table-rebuild hazard",
        "{0} Verify whether the change is metadata-only; for type changes on large tables, use an expand-and-contract shadow column.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG007 = Create("SMG007", "Foreign key added without a matching index",
        "{0} Add a corresponding CreateIndex(...) on the foreign key column(s) in the same migration.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG008 = Create("SMG008", "In-place rename breaks zero-downtime deployments",
        "{0} Add the new column/table, dual-write during transition, deploy app changes, then drop the old identifier later.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG010 = Create("SMG010", "Unbounded UPDATE / DELETE without WHERE clause",
        "{0} Add an explicit WHERE filter or batch updates in chunks.", DiagnosticSeverity.Error);

    public static readonly DiagnosticDescriptor SMG012 = Create("SMG012", "Dynamic SQL execution inside migration",
        "{0} Prefer explicit, static DDL statements in migrations so automated gates can verify safety.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG015 = Create("SMG015", "DROP INDEX detected in migration",
        "{0} Verify index usage stats and drop with ONLINE = ON or CONCURRENTLY.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG017 = Create("SMG017", "Unbounded NVARCHAR(MAX) / VARCHAR(MAX) column added",
        "{0} Specify an explicit bounded length (e.g. [MaxLength(256)]) unless storing large payloads.", DiagnosticSeverity.Info);

    public static readonly DiagnosticDescriptor SMG018 = Create("SMG018", "SELECT * used in schema object or INSERT",
        "{0} List column names explicitly in CREATE VIEW and INSERT ... SELECT statements.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG019 = Create("SMG019", "Duplicate / redundant index on same table and columns",
        "{0} Reuse the existing index or consolidate covering INCLUDE columns.", DiagnosticSeverity.Warning);

    public static readonly DiagnosticDescriptor SMG020 = Create("SMG020", "CREATE TABLE missing PRIMARY KEY",
        "{0} Define an explicit PRIMARY KEY constraint on every table created in migrations.", DiagnosticSeverity.Warning);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } = ImmutableArray.Create(
        SMG001, SMG002, SMG003, SMG004, SMG005, SMG006, SMG007, SMG008,
        SMG010, SMG012, SMG015, SMG017, SMG018, SMG019, SMG020);

    private static DiagnosticDescriptor Create(string id, string title, string messageFormat, DiagnosticSeverity severity) =>
        new(id, title, messageFormat, Category, severity, isEnabledByDefault: true, helpLinkUri: HelpBase + id);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.Analyze | GeneratedCodeAnalysisFlags.ReportDiagnostics);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(AnalyzeUpMethod, SyntaxKind.MethodDeclaration);
    }

    private static void AnalyzeUpMethod(SyntaxNodeAnalysisContext context)
    {
        var method = (MethodDeclarationSyntax)context.Node;
        if (method.Identifier.ValueText != "Up")
            return;

        var filePath = method.SyntaxTree.FilePath ?? string.Empty;
        if (filePath.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)
            || filePath.EndsWith("ModelSnapshot.cs", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var hasMigrationBuilderParam = method.ParameterList.Parameters.Any(p =>
            p.Type != null && p.Type.ToString().IndexOf("MigrationBuilder", StringComparison.Ordinal) >= 0);
        if (!hasMigrationBuilderParam)
            return;

        var sourceText = method.SyntaxTree.GetText(context.CancellationToken);
        var fullText = sourceText.ToString();
        var lines = fullText.Replace("\r\n", "\n").Split('\n');

        var constants = CollectConstants(method.SyntaxTree.GetRoot(context.CancellationToken));
        var createdTables = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var indexedColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var indexSignatures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pendingFks = new List<(InvocationExpressionSyntax Node, string? Table, List<string> Columns, int Line)>();

        // First pass: collect created tables and indexes so order within Up() is handled accurately.
        foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = GetMethodName(invocation);
            if (name is null) continue;

            var line = GetLineNumber(invocation);
            var args = invocation.ArgumentList.Arguments;

            if (name == "CreateTable")
            {
                var tbl = NormalizeId(GetStringArg(args, "name", 0, constants));
                if (!string.IsNullOrEmpty(tbl) && !createdTables.ContainsKey(tbl))
                    createdTables[tbl] = line;
            }
            else if (name == "CreateIndex")
            {
                var tbl = NormalizeId(GetStringArg(args, "table", 1, constants));
                var cols = GetStringOrArrayArg(args, "column", "columns", constants);
                foreach (var c in cols)
                {
                    var normCol = NormalizeId(c);
                    if (string.IsNullOrEmpty(normCol)) continue;
                    indexedColumns.Add(normCol);
                    if (!string.IsNullOrEmpty(tbl))
                        indexedColumns.Add(tbl + "." + normCol);
                }
            }
        }

        // Second pass: emit diagnostics.
        foreach (var invocation in method.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = GetMethodName(invocation);
            if (name is null) continue;

            var line = GetLineNumber(invocation);
            var args = invocation.ArgumentList.Arguments;

            switch (name)
            {
                case "CreateTable":
                {
                    var tbl = GetStringArg(args, "name", 0, constants) ?? string.Empty;
                    var constraintsArg = GetArgument(args, "constraints", -1);
                    var hasPk = constraintsArg != null
                        && constraintsArg.Expression.DescendantNodes()
                            .OfType<InvocationExpressionSyntax>()
                            .Any(inv => GetMethodName(inv) == "PrimaryKey");

                    if (!hasPk)
                    {
                        ReportIfNotSuppressed(context, SMG020, invocation, lines, line,
                            string.IsNullOrEmpty(tbl)
                                ? "CREATE TABLE defines no PRIMARY KEY constraint."
                                : $"Table '{tbl}' is created without a PRIMARY KEY constraint.");
                    }
                    break;
                }

                case "DropTable":
                {
                    var tbl = GetStringArg(args, "name", 0, constants);
                    ReportIfNotSuppressed(context, SMG001, invocation, lines, line,
                        string.IsNullOrEmpty(tbl)
                            ? "Forward migration drops a database table."
                            : $"Forward migration drops table '{tbl}'.");
                    break;
                }

                case "DropColumn":
                {
                    var col = GetStringArg(args, "name", 0, constants);
                    ReportIfNotSuppressed(context, SMG002, invocation, lines, line,
                        string.IsNullOrEmpty(col)
                            ? "Forward migration drops a column."
                            : $"Forward migration drops column '{col}'.");
                    break;
                }

                case "AddColumn":
                {
                    var col = GetStringArg(args, "name", 0, constants) ?? string.Empty;
                    var tbl = GetStringArg(args, "table", 1, constants) ?? string.Empty;
                    var normTbl = NormalizeId(tbl);
                    var isNewTable = !string.IsNullOrEmpty(normTbl)
                        && createdTables.TryGetValue(normTbl, out var createdLine)
                        && createdLine <= line;

                    var isNotNull = IsBoolFalse(args, "nullable");
                    var hasDefault = HasNamed(args, "defaultValue")
                        || HasNamed(args, "defaultValueSql")
                        || HasNamed(args, "computedColumnSql");

                    if (isNotNull && !hasDefault && !isNewTable)
                    {
                        ReportIfNotSuppressed(context, SMG004, invocation, lines, line,
                            $"EF Core AddColumn '{col}' on '{tbl}' specifies nullable: false without defaultValue or defaultValueSql.");
                    }

                    var typeArg = GetStringArg(args, "type", -1, constants);
                    if (typeArg != null && (typeArg.Equals("nvarchar(max)", StringComparison.OrdinalIgnoreCase)
                        || typeArg.Equals("varchar(max)", StringComparison.OrdinalIgnoreCase)))
                    {
                        ReportIfNotSuppressed(context, SMG017, invocation, lines, line,
                            $"Column '{col}' uses unbounded {typeArg.ToUpperInvariant()}.");
                    }
                    break;
                }

                case "AlterColumn":
                {
                    var col = GetStringArg(args, "name", 0, constants);
                    var tbl = NormalizeId(GetStringArg(args, "table", 1, constants));
                    var isNewTable = !string.IsNullOrEmpty(tbl)
                        && createdTables.TryGetValue(tbl, out var createdLine)
                        && createdLine <= line;

                    if (!isNewTable)
                    {
                        ReportIfNotSuppressed(context, SMG006, invocation, lines, line,
                            string.IsNullOrEmpty(col)
                                ? "Migration alters an existing column definition."
                                : $"Migration alters existing column '{col}'.");
                    }
                    break;
                }

                case "CreateIndex":
                {
                    var tbl = NormalizeId(GetStringArg(args, "table", 1, constants));
                    var cols = GetStringOrArrayArg(args, "column", "columns", constants)
                        .Select(NormalizeId)
                        .Where(c => !string.IsNullOrEmpty(c))
                        .ToList();

                    if (!string.IsNullOrEmpty(tbl) && cols.Count > 0)
                    {
                        var sig = $"{tbl}({string.Join(",", cols)})";
                        if (!indexSignatures.Add(sig))
                        {
                            ReportIfNotSuppressed(context, SMG019, invocation, lines, line,
                                $"Duplicate index on {sig} detected in the same migration.");
                        }
                    }
                    break;
                }

                case "AddForeignKey":
                {
                    var tbl = GetStringArg(args, "table", 1, constants);
                    var cols = GetStringOrArrayArg(args, "column", "columns", constants);
                    pendingFks.Add((invocation, tbl, cols, line));
                    break;
                }

                case "RenameTable":
                case "RenameColumn":
                {
                    var target = GetStringArg(args, "name", 0, constants);
                    ReportIfNotSuppressed(context, SMG008, invocation, lines, line,
                        string.IsNullOrEmpty(target)
                            ? $"In-place {name} detected."
                            : $"In-place {name} on '{target}' detected.");
                    break;
                }

                case "DropIndex":
                {
                    var idx = GetStringArg(args, "name", 0, constants);
                    ReportIfNotSuppressed(context, SMG015, invocation, lines, line,
                        string.IsNullOrEmpty(idx)
                            ? "Migration drops an index offline."
                            : $"Migration drops index '{idx}' offline.");
                    break;
                }

                case "Sql":
                {
                    var sqlArg = GetArgument(args, "sql", 0);
                    var rawSql = ExtractString(sqlArg?.Expression, constants);
                    if (!string.IsNullOrWhiteSpace(rawSql))
                    {
                        AnalyzeEmbeddedSql(context, invocation, rawSql!, lines, line);
                    }
                    break;
                }
            }
        }

        foreach (var fk in pendingFks)
        {
            var normTbl = NormalizeId(fk.Table);
            var allIndexed = fk.Columns.Count > 0 && fk.Columns.All(c =>
            {
                var normCol = NormalizeId(c);
                return indexedColumns.Contains(normCol)
                    || (!string.IsNullOrEmpty(normTbl) && indexedColumns.Contains(normTbl + "." + normCol));
            });

            if (!allIndexed)
            {
                var label = fk.Columns.Count > 0 ? string.Join(", ", fk.Columns) : "foreign key";
                ReportIfNotSuppressed(context, SMG007, fk.Node, lines, fk.Line,
                    $"Foreign key on '{label}' has no matching CreateIndex in this migration.");
            }
        }
    }

    private static void AnalyzeEmbeddedSql(
        SyntaxNodeAnalysisContext context,
        InvocationExpressionSyntax invocation,
        string sql,
        string[] lines,
        int line)
    {
        if (Regex.IsMatch(sql, @"\bDROP\s+TABLE\b", RegexOptions.IgnoreCase))
            ReportIfNotSuppressed(context, SMG001, invocation, lines, line, "Embedded migrationBuilder.Sql() drops a table.");

        if (Regex.IsMatch(sql, @"\bDROP\s+COLUMN\b", RegexOptions.IgnoreCase))
            ReportIfNotSuppressed(context, SMG002, invocation, lines, line, "Embedded migrationBuilder.Sql() drops a column.");

        if (Regex.IsMatch(sql, @"\bTRUNCATE\s+TABLE\b", RegexOptions.IgnoreCase))
            ReportIfNotSuppressed(context, SMG003, invocation, lines, line, "Embedded migrationBuilder.Sql() executes TRUNCATE TABLE.");

        if (Regex.IsMatch(sql, @"\bCREATE\s+(?:UNIQUE\s+)?(?:NONCLUSTERED\s+|CLUSTERED\s+)?INDEX\b", RegexOptions.IgnoreCase)
            && !Regex.IsMatch(sql, @"\bONLINE\s*=\s*ON\b|\bCONCURRENTLY\b", RegexOptions.IgnoreCase))
        {
            ReportIfNotSuppressed(context, SMG005, invocation, lines, line, "Embedded CREATE INDEX omits WITH (ONLINE = ON) / CONCURRENTLY.");
        }

        if (Regex.IsMatch(sql, @"\b(?:sp_executesql|EXEC\s*\()", RegexOptions.IgnoreCase))
            ReportIfNotSuppressed(context, SMG012, invocation, lines, line, "Embedded migrationBuilder.Sql() executes dynamic SQL.");

        if (Regex.IsMatch(sql, @"\b(?:CREATE\s+(?:OR\s+ALTER\s+)?VIEW|INSERT\s+INTO)\b[\s\S]*?\bSELECT\s+\*", RegexOptions.IgnoreCase))
            ReportIfNotSuppressed(context, SMG018, invocation, lines, line, "Embedded migrationBuilder.Sql() uses SELECT * in a view or INSERT.");

        // Unbounded UPDATE / DELETE without WHERE
        foreach (Match m in Regex.Matches(sql, @"\b(UPDATE|DELETE\s+FROM)\s+[^\r\n;]+", RegexOptions.IgnoreCase))
        {
            if (!Regex.IsMatch(m.Value, @"\bWHERE\b", RegexOptions.IgnoreCase))
            {
                ReportIfNotSuppressed(context, SMG010, invocation, lines, line,
                    $"Embedded migrationBuilder.Sql() executes an unbounded {m.Groups[1].Value.ToUpperInvariant()} without a WHERE clause.");
                break;
            }
        }
    }

    private static void ReportIfNotSuppressed(
        SyntaxNodeAnalysisContext context,
        DiagnosticDescriptor descriptor,
        SyntaxNode node,
        string[] lines,
        int lineNumber,
        string detail)
    {
        if (IsSuppressed(lines, lineNumber, descriptor.Id))
            return;

        context.ReportDiagnostic(Diagnostic.Create(descriptor, node.GetLocation(), detail));
    }

    private static bool IsSuppressed(string[] lines, int lineNumber, string ruleId)
    {
        for (var i = 0; i < Math.Min(5, lines.Length); i++)
        {
            if (lines[i].IndexOf("sqlguard-ignore-file", StringComparison.OrdinalIgnoreCase) >= 0
                && (lines[i].IndexOf(ruleId, StringComparison.OrdinalIgnoreCase) >= 0
                    || lines[i].IndexOf("all", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
        }

        for (var offset = -1; offset <= 0; offset++)
        {
            var idx = lineNumber - 1 + offset;
            if (idx < 0 || idx >= lines.Length) continue;
            if (lines[idx].IndexOf("sqlguard-ignore", StringComparison.OrdinalIgnoreCase) >= 0
                && (lines[idx].IndexOf(ruleId, StringComparison.OrdinalIgnoreCase) >= 0
                    || lines[idx].IndexOf("all", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
        }

        return false;
    }

    private static int GetLineNumber(SyntaxNode node) =>
        node.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;

    private static string? GetMethodName(InvocationExpressionSyntax invocation) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name switch
            {
                GenericNameSyntax generic => generic.Identifier.ValueText,
                SimpleNameSyntax simple => simple.Identifier.ValueText,
                _ => null
            },
            _ => null
        };

    private static Dictionary<string, string> CollectConstants(SyntaxNode root)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var decl in root.DescendantNodes().OfType<VariableDeclaratorSyntax>())
        {
            if (decl.Initializer?.Value is { } expr && ExtractString(expr, map) is { } val)
                map[decl.Identifier.ValueText] = val;
        }
        return map;
    }

    private static ArgumentSyntax? GetArgument(SeparatedSyntaxList<ArgumentSyntax> args, string name, int posFallback)
    {
        foreach (var a in args)
        {
            if (a.NameColon?.Name.Identifier.ValueText == name)
                return a;
        }
        if (posFallback >= 0 && posFallback < args.Count && args[posFallback].NameColon == null)
            return args[posFallback];
        return null;
    }

    private static bool HasNamed(SeparatedSyntaxList<ArgumentSyntax> args, string name) =>
        args.Any(a => a.NameColon?.Name.Identifier.ValueText == name);

    private static bool IsBoolFalse(SeparatedSyntaxList<ArgumentSyntax> args, string name)
    {
        var a = GetArgument(args, name, -1);
        return a?.Expression is LiteralExpressionSyntax lit && lit.IsKind(SyntaxKind.FalseLiteralExpression);
    }

    private static string? GetStringArg(SeparatedSyntaxList<ArgumentSyntax> args, string name, int pos, Dictionary<string, string> constants) =>
        ExtractString(GetArgument(args, name, pos)?.Expression, constants);

    private static List<string> GetStringOrArrayArg(SeparatedSyntaxList<ArgumentSyntax> args, string single, string plural, Dictionary<string, string> constants)
    {
        var s = GetStringArg(args, single, -1, constants);
        if (s != null && s.Length > 0)
            return new List<string> { s };

        var p = GetArgument(args, plural, -1);
        var list = new List<string>();
        if (p == null) return list;

        foreach (var lit in p.Expression.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>())
        {
            if (lit.IsKind(SyntaxKind.StringLiteralExpression))
                list.Add(lit.Token.ValueText);
        }
        return list;
    }

    private static string? ExtractString(ExpressionSyntax? expr, Dictionary<string, string>? constants)
    {
        if (expr == null) return null;

        if (expr is LiteralExpressionSyntax lit
            && (lit.IsKind(SyntaxKind.StringLiteralExpression)
                || lit.Token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken)
                || lit.Token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken)))
        {
            return lit.Token.ValueText;
        }

        if (expr is IdentifierNameSyntax id && constants != null && constants.TryGetValue(id.Identifier.ValueText, out var val))
            return val;

        if (expr is BinaryExpressionSyntax bin && bin.IsKind(SyntaxKind.AddExpression))
        {
            var l = ExtractString(bin.Left, constants);
            var r = ExtractString(bin.Right, constants);
            return l != null && r != null ? l + r : null;
        }

        if (expr is ParenthesizedExpressionSyntax paren)
            return ExtractString(paren.Expression, constants);

        return null;
    }

    private static string NormalizeId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var cleaned = raw!.Trim().Replace("[", "").Replace("]", "").Replace("\"", "").Replace("`", "");
        var dot = cleaned.LastIndexOf('.');
        return dot >= 0 && dot + 1 < cleaned.Length ? cleaned.Substring(dot + 1) : cleaned;
    }
}
