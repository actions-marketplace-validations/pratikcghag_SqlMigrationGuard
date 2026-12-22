using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using SqlMigrationGuard.Analyzers;
using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Models;

namespace SqlMigrationGuard.Tests;

/// <summary>Shapes found in the migrations of open-source projects that used to raise false alarms.</summary>
public sealed class RealProjectFalseAlarmTests
{
    [Fact]
    public void SameMigrationsForTwoProviders_AreSeparateDatabases()
    {
        const string create = "CREATE TABLE Orders (Id INT PRIMARY KEY, Code INT); CREATE INDEX IX_Orders_Code ON Orders (Code);";
        var findings = ScanFolder(("SqlServer/001_Init.sql", create), ("Postgres/001_Init.sql", create));
        Assert.DoesNotContain("SMG019", findings);
    }

    [Fact]
    public void DuplicateInTheSameFolder_IsStillCaught()
    {
        var findings = ScanFolder(
            ("Migrations/001_Init.sql", "CREATE INDEX IX_Orders_Code ON Orders (Code);"),
            ("Migrations/002_Again.sql", "CREATE INDEX IX_Orders_Code2 ON Orders (Code);"));
        Assert.Contains("SMG019", findings);
    }

    [Fact]
    public void ReplacingAnIndexInOneMigration_IsNotADuplicate()
    {
        var findings = ScanFolder(
            ("Migrations/001_Init.sql", "CREATE INDEX IX_Orders_Code ON Orders (Code);"),
            ("Migrations/002_Unique.sql", "DROP INDEX IX_Orders_Code ON Orders;\nCREATE UNIQUE INDEX IX_Orders_Code ON Orders (Code);"));
        Assert.DoesNotContain("SMG019", findings);
    }

    [Fact]
    public void CreatingTheReplacementBeforeDroppingTheOldIndex_IsNotADuplicate()
    {
        var findings = ScanFolder(
            ("Migrations/001_Init.sql", "CREATE INDEX IX_Orders_Code ON Orders (Code);"),
            ("Migrations/002_V2.sql", "CREATE INDEX IX_Orders_CodeV2 ON Orders (Code) INCLUDE (Total);\nDROP INDEX IX_Orders_Code ON Orders;"));
        Assert.DoesNotContain("SMG019", findings);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.Touch @Id INT AS BEGIN UPDATE dbo.Orders SET Seen = 1; DELETE FROM dbo.Old WHERE Id = @Id; END")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.Touch AS UPDATE dbo.Orders SET Seen = 1 WHERE Id = 1;")]
    [InlineData("CREATE PROCEDURE dbo.Inner1 AS UPDATE dbo.Orders SET Seen = 1;\nGO\nCREATE PROCEDURE dbo.Outer1 AS EXEC dbo.Inner1;")]
    [InlineData("ALTER TRIGGER dbo.T ON dbo.Orders AFTER INSERT AS UPDATE dbo.Orders SET Seen = 1;")]
    [InlineData("CREATE OR REPLACE FUNCTION touch() RETURNS void LANGUAGE sql AS $$ UPDATE orders SET seen = true; $$;")]
    // One statement ScriptDom cannot read makes the fallback scanner go over the whole file.
    [InlineData("ALTER TABLE a ADD COLUMN IF NOT EXISTS b int;\nGO\nCREATE PROCEDURE dbo.Touch AS BEGIN\nSELECT 1;\nUPDATE dbo.Orders SET Seen = 1;\nEND\nGO")]
    public void DefiningARoutine_DoesNotRunItsBody(string sql)
    {
        var findings = Scan(sql);
        Assert.DoesNotContain("SMG010", findings);
        Assert.DoesNotContain("SMG016", findings);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.Touch AS SELECT 1;\nGO\nUPDATE dbo.Orders SET Seen = 1;")]
    [InlineData("ALTER TABLE a ADD COLUMN IF NOT EXISTS b int;\nGO\nCREATE PROCEDURE dbo.Touch AS SELECT 1;\nGO\nUPDATE dbo.Orders SET Seen = 1;")]
    [InlineData("CREATE FUNCTION touch() RETURNS void LANGUAGE sql AS $$ SELECT 1; $$;\nUPDATE orders SET seen = true;")]
    [InlineData("CREATE TRIGGER t AFTER INSERT ON orders FOR EACH ROW EXECUTE FUNCTION touch();\nUPDATE orders SET seen = true;")]
    public void StatementAfterARoutine_IsStillChecked(string sql) => Assert.Contains("SMG010", Scan(sql));

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.Backfill AS UPDATE dbo.Orders SET Seen = 1;\nGO\nEXEC dbo.Backfill;\nGO\nDROP PROCEDURE dbo.Backfill;")]
    [InlineData("CREATE PROCEDURE Backfill()\nBEGIN\n  UPDATE `Orders` SET Seen = 1;\nEND;\nCALL Backfill();\nDROP PROCEDURE Backfill;")]
    public void ProcedureCalledByTheSameScript_IsChecked(string sql) => Assert.Contains("SMG010", Scan(sql));

    [Fact]
    public void DropExisting_ReplacesTheIndex()
    {
        var findings = ScanFolder(
            ("Migrations/001_Init.sql", "CREATE INDEX IX_Orders_Code ON Orders (Code);"),
            ("Migrations/002_Include.sql", "CREATE INDEX IX_Orders_Code ON Orders (Code) INCLUDE (Total) WITH (DROP_EXISTING = ON);"));
        Assert.DoesNotContain("SMG019", findings);
    }

    [Fact]
    public void SelectStarInsideAProcedure_IsStillReported() =>
        Assert.Contains("SMG018", Scan("CREATE PROCEDURE dbo.Copy AS INSERT INTO dbo.A SELECT * FROM dbo.B;"));

    [Fact]
    public void IndexSyntaxDecidesWhichDatabaseRuleApplies()
    {
        var tsql = Scan("CREATE INDEX [IX_Code] ON [Orders] ([Code]);");
        Assert.Contains("SMG005", tsql);
        Assert.DoesNotContain("SMG009", tsql);

        var postgres = Scan("CREATE INDEX IF NOT EXISTS ix_code ON orders (code);");
        Assert.Contains("SMG009", postgres);
        Assert.DoesNotContain("SMG005", postgres);
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.Movie (Id INT NOT NULL PRIMARY KEY);\nALTER TABLE dbo.Movie ADD CONSTRAINT FK FOREIGN KEY (Id) REFERENCES dbo.Item (Id);")]
    [InlineData("ALTER TABLE ONLY \"Movie\" ADD CONSTRAINT \"PK\" PRIMARY KEY (\"Id\");\nALTER TABLE ONLY \"Movie\" ADD CONSTRAINT \"FK\" FOREIGN KEY (\"Id\") REFERENCES \"Item\"(\"Id\") ON DELETE CASCADE;")]
    public void ForeignKeyOnThePrimaryKey_AlreadyHasAnIndex(string sql) => Assert.DoesNotContain("SMG007", Scan(sql));

    [Fact]
    public void PrimaryKeyOfAnotherTable_DoesNotCountAsTheIndex() =>
        Assert.Contains("SMG007", Scan("CREATE TABLE dbo.Item (Id INT NOT NULL PRIMARY KEY);\nALTER TABLE dbo.Movie ADD CONSTRAINT FK FOREIGN KEY (Id) REFERENCES dbo.Item (Id);"));

    public static TheoryData<string, string, bool> EfCoreShapes => new()
    {
        { "SMG007", """b.CreateTable(name: "Movie", columns: t => t, constraints: t => { t.PrimaryKey("PK", x => x.Id); }); b.AddForeignKey(name: "FK", table: "Movie", column: "Id", principalTable: "Item");""", false },
        { "SMG007", """b.CreateIndex("IX", "Movie", "ItemId"); b.AddForeignKey("FK", "Movie", "ItemId", "Item");""", false },
        { "SMG007", """b.AddForeignKey("FK", "Movie", "ItemId", "Item");""", true },
        { "SMG019", """b.CreateIndex(name: "IX", table: "Movie", column: "Code"); b.DropIndex(name: "IX", table: "Movie"); b.CreateIndex(name: "IX", table: "Movie", column: "Code", unique: true);""", false },
        { "SMG019", """b.CreateIndex(name: "IX", table: "Movie", column: "Code"); b.CreateIndex(name: "IX2", table: "Movie", column: "Code");""", true },
        { "SMG004", """b.AddColumn<long>(name: "Id", table: "Movie", nullable: false).Annotation("Oracle:Identity", "START WITH 1");""", false },
        { "SMG004", """b.AddColumn<long>(name: "Rank", table: "Movie", nullable: false).Annotation("Relational:Collation", "C");""", true },
    };

    [Theory]
    [MemberData(nameof(EfCoreShapes))]
    public async Task CliAndIdeAgreeOnEfCoreShapes(string ruleId, string calls, bool expected)
    {
        var source = $"public class M {{ protected void Up(MigrationBuilder b)\n{{\n{calls.Replace("; ", ";\n")}\n}} }}";
        var cli = new MigrationAnalyzer().AnalyzeContent("20261222_M.cs", source, MigrationFileKind.EfCoreMigration);
        Assert.Equal(expected, cli.Any(f => f.RuleId == ruleId));

        var compilation = CSharpCompilation.Create("Shapes", [CSharpSyntaxTree.ParseText(source, path: "20261222_M.cs")]);
        var diagnostics = await compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new EfCoreMigrationDiagnosticAnalyzer()))
            .GetAnalyzerDiagnosticsAsync();
        Assert.DoesNotContain(diagnostics, d => d.Id == "AD0001");
        Assert.Equal(expected, diagnostics.Any(d => d.Id == ruleId));
    }

    private static List<string> Scan(string sql) =>
        new MigrationAnalyzer().AnalyzeContent("001.sql", sql, MigrationFileKind.TSqlScript).Select(f => f.RuleId).ToList();

    private static List<string> ScanFolder(params (string Path, string Sql)[] files)
    {
        var root = Directory.CreateTempSubdirectory("sqlguard-real-").FullName;
        try
        {
            foreach (var (path, sql) in files)
            {
                var full = Path.Combine(root, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, sql);
            }
            return new MigrationAnalyzer().AnalyzePath(root).Findings.Select(f => f.RuleId).ToList();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
