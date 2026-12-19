using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SqlMigrationGuard.Core.Parsing;

/// <summary>
/// Parses EF Core C# migrations using Roslyn's CSharpSyntaxTree.
/// Walks only Up(MigrationBuilder) invocations (ignoring Down() and comments),
/// tracks stateful schema context (tables &amp; indexes created in the same migration),
/// and extracts raw SQL strings from migrationBuilder.Sql(...) into TSqlAstAnalyzer.
/// </summary>
public static class RoslynEfCoreAnalyzer
{
    public static ParsedMigration Parse(string csharpCode)
    {
        var parsed = new ParsedMigration { UsedAstParser = true };
        var tree = CSharpSyntaxTree.ParseText(csharpCode);
        var root = tree.GetRoot();

        // Prefer Up(MigrationBuilder ...) method body; fall back to full root for standalone snippets.
        SyntaxNode scope = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m =>
                m.Identifier.ValueText == "Up"
                && m.ParameterList.Parameters.Any(p => p.Type?.ToString().Contains("MigrationBuilder", StringComparison.Ordinal) == true))
            ?? root;

        foreach (var invocation in scope.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var methodName = GetMethodName(invocation);
            if (string.IsNullOrEmpty(methodName))
                continue;

            var line = invocation.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
            var args = invocation.ArgumentList.Arguments;

            switch (methodName)
            {
                case "CreateTable":
                {
                    var tableName = GetStringArg(args, "name", 0);
                    parsed.RecordCreatedTable(tableName, line);
                    parsed.RecordDdl(line);
                    var constraintsArg = GetArgument(args, "constraints", -1);
                    var hasPk = constraintsArg is not null
                        && constraintsArg.Expression.DescendantNodes()
                            .OfType<InvocationExpressionSyntax>()
                            .Any(inv => GetMethodName(inv) == "PrimaryKey");
                    parsed.CreateTables.Add(new CreateTableOp(tableName ?? string.Empty, hasPk, line));
                    break;
                }

                case "DropTable":
                {
                    var tableName = GetStringArg(args, "name", 0) ?? string.Empty;
                    parsed.DropTables.Add(new DropTableOp(tableName, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "DropColumn":
                {
                    var colName = GetStringArg(args, "name", 0);
                    var tableName = GetStringArg(args, "table", 1);
                    parsed.DropColumns.Add(new DropColumnOp(tableName, colName, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "DropIndex":
                {
                    var indexName = GetStringArg(args, "name", 0);
                    var tableName = GetStringArg(args, "table", 1);
                    parsed.DropIndexes.Add(new DropIndexOp(indexName, tableName, IsOnlineOrConcurrent: false, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "AddColumn":
                {
                    var colName = GetStringArg(args, "name", 0) ?? string.Empty;
                    var tableName = GetStringArg(args, "table", 1) ?? string.Empty;
                    var isNotNull = IsBoolArgFalse(args, "nullable");
                    var hasDefault = HasNamedArg(args, "defaultValue")
                        || HasNamedArg(args, "defaultValueSql")
                        || HasNamedArg(args, "computedColumnSql");
                    var typeArg = GetStringArg(args, "type", -1);
                    var isUnboundedMax = typeArg is not null
                        && (typeArg.Equals("nvarchar(max)", StringComparison.OrdinalIgnoreCase)
                            || typeArg.Equals("varchar(max)", StringComparison.OrdinalIgnoreCase));

                    parsed.AddColumns.Add(new AddColumnOp(tableName, colName, isNotNull, hasDefault, isUnboundedMax, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "AlterColumn":
                {
                    var colName = GetStringArg(args, "name", 0);
                    var tableName = GetStringArg(args, "table", 1);
                    parsed.AlterColumns.Add(new AlterColumnOp(tableName, colName, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "CreateIndex":
                {
                    var indexName = GetStringArg(args, "name", 0);
                    var tableName = GetStringArg(args, "table", 1);
                    var cols = GetStringOrStringArrayArg(args, "column", "columns");
                    foreach (var c in cols)
                        parsed.RecordIndexedColumn(tableName, c);

                    parsed.CreateIndexes.Add(new CreateIndexOp(indexName, tableName, cols, HasOnlineOn: false, HasConcurrently: false, IsClusteredOrNonClusteredExplicit: false, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "AddForeignKey":
                {
                    var tableName = GetStringArg(args, "table", 1);
                    var cols = GetStringOrStringArrayArg(args, "column", "columns");
                    parsed.AddForeignKeys.Add(new AddForeignKeyOp(tableName, cols, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "RenameTable":
                case "RenameColumn":
                {
                    var target = GetStringArg(args, "name", 0);
                    parsed.Renames.Add(new RenameOp(methodName, target, line));
                    parsed.RecordDdl(line);
                    break;
                }

                case "Sql":
                {
                    var sqlArg = GetArgument(args, "sql", 0);
                    var rawSql = TryExtractConstantString(sqlArg?.Expression);
                    if (!string.IsNullOrWhiteSpace(rawSql))
                    {
                        var sqlLine = sqlArg!.GetLocation().GetMappedLineSpan().StartLinePosition.Line + 1;
                        var embedded = TSqlAstAnalyzer.Parse(rawSql);
                        parsed.MergeFromEmbeddedSql(embedded, sqlLine);
                    }
                    break;
                }
            }
        }

        return parsed;
    }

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

    private static ArgumentSyntax? GetArgument(SeparatedSyntaxList<ArgumentSyntax> args, string name, int positionalFallback)
    {
        foreach (var arg in args)
        {
            if (arg.NameColon?.Name.Identifier.ValueText == name)
                return arg;
        }

        if (positionalFallback >= 0 && positionalFallback < args.Count && args[positionalFallback].NameColon is null)
            return args[positionalFallback];

        return null;
    }

    private static bool HasNamedArg(SeparatedSyntaxList<ArgumentSyntax> args, string name) =>
        args.Any(a => a.NameColon?.Name.Identifier.ValueText == name);

    private static bool IsBoolArgFalse(SeparatedSyntaxList<ArgumentSyntax> args, string name)
    {
        var arg = GetArgument(args, name, -1);
        return arg?.Expression is LiteralExpressionSyntax literal
            && literal.IsKind(SyntaxKind.FalseLiteralExpression);
    }

    private static string? GetStringArg(SeparatedSyntaxList<ArgumentSyntax> args, string name, int positionalFallback)
    {
        var arg = GetArgument(args, name, positionalFallback);
        return TryExtractConstantString(arg?.Expression);
    }

    private static IReadOnlyList<string> GetStringOrStringArrayArg(SeparatedSyntaxList<ArgumentSyntax> args, string singleName, string pluralName)
    {
        var single = GetStringArg(args, singleName, -1);
        if (!string.IsNullOrEmpty(single))
            return [single];

        var pluralArg = GetArgument(args, pluralName, -1);
        if (pluralArg is null) return [];

        var results = new List<string>();
        foreach (var literal in pluralArg.Expression.DescendantNodesAndSelf().OfType<LiteralExpressionSyntax>())
        {
            if (literal.IsKind(SyntaxKind.StringLiteralExpression))
                results.Add(literal.Token.ValueText);
        }
        return results;
    }

    private static string? TryExtractConstantString(ExpressionSyntax? expression)
    {
        if (expression is null) return null;

        return expression switch
        {
            LiteralExpressionSyntax lit when lit.IsKind(SyntaxKind.StringLiteralExpression) => lit.Token.ValueText,
            BinaryExpressionSyntax bin when bin.IsKind(SyntaxKind.AddExpression) =>
                TryExtractConstantString(bin.Left) is { } left && TryExtractConstantString(bin.Right) is { } right
                    ? left + right
                    : null,
            ParenthesizedExpressionSyntax paren => TryExtractConstantString(paren.Expression),
            _ => null
        };
    }
}
