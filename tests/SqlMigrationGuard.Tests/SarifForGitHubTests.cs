using System.Text.Json;
using SqlMigrationGuard.Cli.Formatters;
using SqlMigrationGuard.Core.Analyzers;

namespace SqlMigrationGuard.Tests;

/// <summary>GitHub code scanning rejects the whole report when one field is not in the SARIF format.</summary>
public sealed class SarifForGitHubTests : IDisposable
{
    private readonly string _repo = Directory.CreateTempSubdirectory("sqlguard-sarif-").FullName;

    [Theory]
    [InlineData("")]
    [InlineData("DROP TABLE Orders;")]
    public void Report_HasOnlyTheFieldsSarifAllows(string sql)
    {
        using var report = Sarif("Migrations/001.sql", sql);
        Assert.Equal(["$schema", "version", "runs"], report.RootElement.EnumerateObject().Select(p => p.Name));
    }

    [Theory]
    [InlineData("Migrations/001.sql", "Migrations/001.sql")]
    [InlineData("My App/Migrations/001 #1.sql", "My%20App/Migrations/001%20%231.sql")]
    public void Finding_PointsToTheFileFromTheRootOfTheRepository(string file, string expected)
    {
        Directory.CreateDirectory(Path.Combine(_repo, ".git"));
        using var report = Sarif(file, "DROP TABLE Orders;");
        var location = report.RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("locations")[0];
        Assert.Equal(expected, location.GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
    }

    public void Dispose() => Directory.Delete(_repo, recursive: true);

    private JsonDocument Sarif(string file, string sql)
    {
        var full = Path.Combine(_repo, file);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, sql);
        return JsonDocument.Parse(ReportFormatter.Format(new MigrationAnalyzer().AnalyzePath(_repo), "sarif"));
    }
}
