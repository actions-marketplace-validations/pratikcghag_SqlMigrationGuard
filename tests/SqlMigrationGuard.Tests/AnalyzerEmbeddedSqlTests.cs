using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using SqlMigrationGuard.Analyzers;

namespace SqlMigrationGuard.Tests;

/// <summary>Covers raw SQL inside migrationBuilder.Sql(...) as seen by the IDE analyzer.</summary>
public sealed class AnalyzerEmbeddedSqlTests
{
    [Theory]
    [InlineData("SMG001", "DROP TABLE dbo.Users;")]
    [InlineData("SMG002", "ALTER TABLE dbo.Users DROP COLUMN Legacy;")]
    [InlineData("SMG003", "TRUNCATE TABLE dbo.AuditLogs;")]
    [InlineData("SMG005", "CREATE INDEX IX_Code ON dbo.Orders (Code);")]
    [InlineData("SMG010", "UPDATE dbo.Orders\nSET Status = 1;")]
    [InlineData("SMG010", "DELETE dbo.Orders;")]
    [InlineData("SMG012", "EXEC (@sql);")]
    [InlineData("SMG018", "CREATE VIEW dbo.V AS SELECT * FROM dbo.Orders;")]
    public async Task CatchesHazard(string ruleId, string sql) =>
        Assert.Contains(ruleId, await AnalyzeSqlAsync(sql));

    [Theory]
    [InlineData("SMG001", "INSERT INTO dbo.Notes (Body) VALUES (N'DROP TABLE dbo.Users;');")]
    [InlineData("SMG001", "-- DROP TABLE dbo.Users;\nSELECT 1;")]
    [InlineData("SMG001", "DROP TABLE #Batch;")]
    [InlineData("SMG005", "CREATE INDEX IX_Code ON dbo.Orders (Code) WITH (ONLINE = ON);")]
    [InlineData("SMG010", "UPDATE dbo.Orders\nSET Status = 1\nWHERE Status IS NULL;")]
    [InlineData("SMG010", "DELETE FROM dbo.Orders\nWHERE Status = 9;")]
    [InlineData("SMG010", "ALTER TABLE dbo.O ADD CONSTRAINT FK FOREIGN KEY (C) REFERENCES dbo.C (Id) ON UPDATE CASCADE;")]
    [InlineData("SMG012", "EXEC dbo.RefreshOrderTotals;")]
    [InlineData("SMG018", "INSERT INTO dbo.A (Id) SELECT b.Id FROM dbo.B b WHERE NOT EXISTS (SELECT * FROM dbo.A a WHERE a.Id = b.Id);")]
    public async Task StaysQuietOnSafeEquivalent(string ruleId, string sql) =>
        Assert.DoesNotContain(ruleId, await AnalyzeSqlAsync(sql));

    private static async Task<IEnumerable<string>> AnalyzeSqlAsync(string sql)
    {
        var source = $$"""
            public class MigrationBuilder { public void Sql(string sql) { } }
            public class M
            {
                protected void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.Sql({{SymbolDisplay.FormatLiteral(sql, quote: true)}});
                }
            }
            """;
        var compilation = CSharpCompilation.Create(
            "EmbeddedSql",
            [CSharpSyntaxTree.ParseText(source, path: "20261222_M.cs")],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var diagnostics = await compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new EfCoreMigrationDiagnosticAnalyzer()))
            .GetAnalyzerDiagnosticsAsync();

        // AD0001 means the analyzer itself crashed, which must never pass as "no findings".
        Assert.DoesNotContain(diagnostics, d => d.Id == "AD0001");
        return diagnostics.Select(d => d.Id).Distinct();
    }
}
