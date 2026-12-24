using System.Diagnostics;
using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Configuration;

namespace SqlMigrationGuard.Tests;

/// <summary>What the path of a script says about it: undo scripts, and the database it is written for.</summary>
public sealed class MigrationPathTests : IDisposable
{
    private const string CreateIndex = "CREATE INDEX IX_Orders_Code ON Orders (Code);";
    private const string DropTable = "DROP TABLE Orders;";

    private readonly string _root = Directory.CreateTempSubdirectory("sqlguard-path-").FullName;

    [Theory]
    [InlineData("migrations/000006_orders.down.sql")]
    [InlineData("migrations/AddOrders.Down.sql")]
    [InlineData("migrations/2026-10-01-120000_orders/down.sql")]
    [InlineData("migrations/U2__orders.sql")]
    [InlineData("migrations/U2.1__orders.sql")]
    public void UndoScript_IsNotAForwardMigration(string path)
    {
        Write(path, DropTable);
        var report = new MigrationAnalyzer().AnalyzePath(_root);
        Assert.Empty(report.Findings);
        Assert.Empty(report.ScannedFiles);
    }

    [Theory]
    [InlineData("migrations/000006_orders.up.sql")]
    [InlineData("migrations/000006_orders.sql")]
    [InlineData("migrations/007_shutdown.sql")]
    [InlineData("migrations/008_down_payments.sql")]
    [InlineData("migrations/Down/001_orders.sql")]
    [InlineData("migrations/V2__orders.sql")]
    [InlineData("migrations/U2_orders.sql")]
    [InlineData("migrations/Users__orders.sql")]
    public void OtherScripts_AreStillChecked(string path)
    {
        Write(path, DropTable);
        Assert.Contains("SMG001", Scan());
    }

    [Fact]
    public void UndoScript_IsCheckedWhenAskedForByName()
    {
        var file = Write("migrations/000006_orders.down.sql", DropTable);
        Assert.Contains("SMG001", Scan(file));
    }

    [Fact]
    public void UndoScript_IsSkippedInAGitDiff()
    {
        Git("init", "-q");
        Write("migrations/001_orders.up.sql", "SELECT 1;");
        Write("migrations/001_orders.down.sql", "SELECT 1;");
        Git("add", ".");
        Git("-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "init");
        Write("migrations/001_orders.up.sql", "DROP TABLE Customers;");
        Write("migrations/001_orders.down.sql", DropTable);

        var finding = Assert.Single(new MigrationAnalyzer().AnalyzeGitDiff(_root, "HEAD").Findings);
        Assert.EndsWith("001_orders.up.sql", finding.FilePath);
    }

    [Theory]
    [InlineData("Storage.MsSql/Migrations/V003.sql", "SMG005")]
    [InlineData("App.SqlServer/Migrations/V003.sql", "SMG005")]
    [InlineData("sql-server/V003.sql", "SMG005")]
    [InlineData("Storage.PostgreSql/Migrations/V003.sql", "SMG009")]
    [InlineData("PostgresMigrations/V003.sql", "SMG009")]
    [InlineData("App.Npgsql/V003.sql", "SMG009")]
    [InlineData("Storage.Sqlite/Migrations/V003.sql", "")]
    [InlineData("MySqlMigrations/V003.sql", "")]
    [InlineData("MySqlServer/V003.sql", "")]
    [InlineData("MariaDb/V003.sql", "")]
    // The folder nearest to the script decides.
    [InlineData("Postgres/SqlServer/V003.sql", "SMG005")]
    // Nothing says which database it is, or the name says two: keep both.
    [InlineData("Migrations/V003.sql", "SMG005,SMG009")]
    [InlineData("SqlServerToPostgres/V003.sql", "SMG005,SMG009")]
    [InlineData("Migrations/V003_copy_from_mysql.sql", "SMG005,SMG009")]
    [InlineData("Migrations/V003_drop_postgres_import.sql", "SMG005,SMG009")]
    public void DatabaseNamedInTheFolder_PicksTheIndexRule(string path, string expected)
    {
        Write(path, CreateIndex);
        Assert.Equal(expected, IndexRules(Scan()));
    }

    [Fact]
    public void SameScriptForSeveralDatabases_IsReadFromTheFileName()
    {
        Write("migrations/4.6/add_index_sqlServer.sql", CreateIndex);
        Write("migrations/4.6/add_index_postgres.sql", CreateIndex);
        Write("migrations/4.6/add_index_sqlite.sql", CreateIndex);

        var findings = new MigrationAnalyzer().AnalyzePath(_root).Findings
            .Where(f => f.RuleId is "SMG005" or "SMG009")
            .Select(f => $"{Path.GetFileName(f.FilePath)} {f.RuleId}")
            .Order(StringComparer.Ordinal);
        Assert.Equal(["add_index_postgres.sql SMG009", "add_index_sqlServer.sql SMG005"], findings);
    }

    [Fact]
    public void EmbeddedSqlInAnEfCoreMigration_UsesTheFolderToo()
    {
        Write("App.EntityFramework.SqlServer/Migrations/20261001_AddIndex.cs", $$"""
            public partial class AddIndex : Migration
            {
                protected override void Up(MigrationBuilder migrationBuilder)
                {
                    migrationBuilder.Sql("{{CreateIndex}}");
                }
            }
            """);
        Assert.Equal("SMG005", IndexRules(Scan()));
    }

    [Fact]
    public void ChosenDialect_WinsOverTheFolder()
    {
        Write("SqlServer/V003.sql", CreateIndex);
        var config = new SqlGuardConfig { Dialect = DatabaseDialect.PostgreSql };
        var findings = new MigrationAnalyzer().AnalyzePath(_root, config).Findings.Select(f => f.RuleId);
        Assert.Equal("SMG009", IndexRules(findings));
    }

    [Fact]
    public void RulesForEveryDatabase_StillRunInANamedFolder()
    {
        Write("Storage.Sqlite/V003.sql", DropTable);
        Assert.Contains("SMG001", Scan());
    }

    [Fact]
    public void FolderTheRepositoryWasClonedInto_DoesNotMatter()
    {
        var clone = Path.Combine(_root, "postgres-work", "sqlite-demo");
        Directory.CreateDirectory(Path.Combine(clone, ".git"));
        Write("postgres-work/sqlite-demo/Migrations/V003.sql", CreateIndex);

        Assert.Equal("SMG005,SMG009", IndexRules(Scan(clone)));
        Assert.Equal("SMG005,SMG009", IndexRules(Scan(Path.Combine(clone, "Migrations"))));
    }

    [Fact]
    public void ScanningTheNamedFolderItself_GivesTheSameAnswer()
    {
        Write("SqlServer/Migrations/V003.sql", CreateIndex);
        Directory.CreateDirectory(Path.Combine(_root, ".git"));
        Assert.Equal("SMG005", IndexRules(Scan()));
        Assert.Equal("SMG005", IndexRules(Scan(Path.Combine(_root, "SqlServer"))));
        Assert.Equal("SMG005", IndexRules(Scan(Path.Combine(_root, "SqlServer", "Migrations"))));
        Assert.Equal("SMG005", IndexRules(Scan(Path.Combine(_root, "SqlServer", "Migrations", "V003.sql"))));
    }

    public void Dispose()
    {
        // Git marks its object files read-only, which stops a recursive delete on Windows.
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }

    private List<string> Scan(string? path = null) =>
        new MigrationAnalyzer().AnalyzePath(path ?? _root).Findings.Select(f => f.RuleId).ToList();

    private static string IndexRules(IEnumerable<string> ruleIds) =>
        string.Join(",", ruleIds.Where(r => r is "SMG005" or "SMG009").Order(StringComparer.Ordinal));

    private string Write(string path, string content)
    {
        var full = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        return full;
    }

    private void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git", args) { WorkingDirectory = _root, UseShellExecute = false, CreateNoWindow = true };
        using var process = Process.Start(start)!;
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }
}
