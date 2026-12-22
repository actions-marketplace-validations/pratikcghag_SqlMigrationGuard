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
    [InlineData("SMG008", "EXEC sp_rename '[dbo].[Orders].[IX_Old]', 'IX_New', 'INDEX';", false)]
    [InlineData("SMG008", "EXEC sp_rename @objname = 'dbo.Orders.IX_Old', @newname = 'IX_New', @objtype = 'INDEX';", false)]
    [InlineData("SMG008", "EXEC sp_rename 'dbo.Orders.Code', 'OrderCode', 'COLUMN';", true)]
    [InlineData("SMG008", "EXEC sp_rename 'dbo.Orders', 'CustomerOrders';", true)]
    [InlineData("SMG018", "INSERT INTO dbo.A (Id) SELECT b.Id FROM dbo.B b WHERE b.Id IN (SELECT * FROM @Ids);", false)]
    [InlineData("SMG018", "INSERT INTO a (id) SELECT b.id::int FROM b WHERE b.id IN (SELECT * FROM c);", false)]
    [InlineData("SMG018", "INSERT INTO dbo.A SELECT * FROM dbo.B WHERE Id IN (SELECT Id FROM dbo.C);", true)]
    [InlineData("SMG018", "INSERT INTO dbo.A SELECT x.* FROM (SELECT * FROM dbo.B) x;", true)]
    [InlineData("SMG016", "WHILE @@FETCH_STATUS = 0 BEGIN UPDATE dbo.Orders SET Seen = 1 WHERE Id = @Id; FETCH NEXT FROM c INTO @Id; END", false)]
    [InlineData("SMG016", "WHILE @i < 3 BEGIN SET @i += 1; END; UPDATE dbo.Orders SET Seen = 1 WHERE Seen IS NULL;", true)]
    [InlineData("SMG010", "WHILE @i < 3 BEGIN UPDATE dbo.Orders SET Seen = 1; END", true)]
    public void SqlShapesFromRealScripts(string ruleId, string sql, bool expected) => Assert.Equal(expected, Scan(sql).Contains(ruleId));

    public static TheoryData<string, string, bool> ColumnChanges => new()
    {
        { "allow NULL rewrites indexes, SQL Server", """b.AlterColumn<string>(name: "C", table: "T", type: "nvarchar(200)", nullable: true, oldClrType: typeof(string), oldType: "nvarchar(200)");""", true },
        { "new default, SQL Server", """b.AlterColumn<string>(name: "C", table: "T", type: "nvarchar(200)", nullable: false, defaultValue: "x", oldClrType: typeof(string), oldType: "nvarchar(200)");""", false },
        { "allow NULL, PostgreSQL", """b.AlterColumn<string>(name: "C", table: "T", type: "character varying(20)", nullable: true, oldClrType: typeof(string), oldType: "character varying(20)");""", false },
        { "drop default, PostgreSQL", """b.AlterColumn<int>(name: "Id", table: "T", type: "integer", nullable: false, oldClrType: typeof(int), oldType: "integer", oldDefaultValue: 1); b.AddColumn<string>(name: "D", table: "T", type: "jsonb", nullable: true);""", false },
        { "wider text, PostgreSQL", """b.AlterColumn<string>(name: "C", table: "T", type: "character varying(200)", nullable: true, oldNullable: true, oldClrType: typeof(string), oldType: "character varying(20)");""", false },
        { "no limit, PostgreSQL", """b.AlterColumn<string>(name: "C", table: "T", type: "text", nullable: false, oldClrType: typeof(string), oldType: "character varying(20)");""", false },
        { "wider text rebuilds indexes, SQL Server", """b.AlterColumn<string>(name: "C", table: "T", type: "nvarchar(200)", nullable: true, oldNullable: true, oldClrType: typeof(string), oldType: "nvarchar(20)");""", true },
        { "narrower text, PostgreSQL", """b.AlterColumn<string>(name: "C", table: "T", type: "character varying(20)", nullable: true, oldNullable: true, oldClrType: typeof(string), oldType: "character varying(200)");""", true },
        { "made required, SQL Server", """b.AlterColumn<string>(name: "C", table: "T", type: "nvarchar(200)", nullable: false, defaultValue: "", oldNullable: true, oldClrType: typeof(string), oldType: "nvarchar(200)");""", true },
        { "allow NULL, MySQL", """b.AlterColumn<string>(name: "C", table: "T", type: "longtext", nullable: true, oldClrType: typeof(string), oldType: "longtext");""", true },
        { "allow NULL, SQLite", """b.AlterColumn<string>(name: "C", table: "T", type: "TEXT", nullable: true, oldClrType: typeof(string), oldType: "TEXT");""", true },
        { "allow NULL, database unclear", """b.AlterColumn<string>(name: "C", table: "T", type: "varchar(20)", nullable: true, oldClrType: typeof(string), oldType: "varchar(20)");""", true },
        { "mixed databases", """b.AlterColumn<string>(name: "C", table: "T", type: "nvarchar(20)", nullable: true, oldClrType: typeof(string), oldType: "nvarchar(20)").Annotation("Npgsql:X", 1).OldAnnotation("Npgsql:X", 1);""", true },
        { "collation changed", """b.AlterColumn<string>(name: "C", table: "T", type: "nvarchar(20)", nullable: true, collation: "A", oldCollation: "B", oldClrType: typeof(string), oldType: "nvarchar(20)");""", true },
        { "annotation changed", """b.AlterColumn<string>(name: "C", table: "T", type: "nvarchar(20)", nullable: true, oldClrType: typeof(string), oldType: "nvarchar(20)").Annotation("SqlServer:Sparse", true);""", true },
        { "type not stated", """b.AlterColumn<string>(name: "C", table: "T", nullable: true, oldClrType: typeof(string)).Annotation("SqlServer:X", 1).OldAnnotation("SqlServer:X", 1);""", true },
    };

    [Theory]
    [MemberData(nameof(ColumnChanges))]
    public async Task OnlyColumnChangesThatCanBeSlow_AreReported(string change, string calls, bool expected)
    {
        Assert.NotEmpty(change);
        await CliAndIdeAgreeOnEfCoreShapes("SMG006", calls, expected);
    }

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
