using SqlMigrationGuard.Core.Analyzers;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Planning;

namespace SqlMigrationGuard.Tests;

/// <summary>
/// The copy step has to pick up rows an older version of the app changed after both columns were filled.
/// samples/rename-a-column shows the value that gets lost when it only looks for NULL.
/// </summary>
public sealed class PlanCopyStepTests
{
    [Theory]
    [InlineData("EXEC sp_rename 'dbo.Users.FullName', 'DisplayName', 'COLUMN';", "SMG008")]
    [InlineData("ALTER TABLE dbo.Invoices ALTER COLUMN Amount DECIMAL(18,4) NOT NULL;", "SMG006")]
    public void CopyBetweenTwoColumns_ComparesTheValues(string sql, string ruleId)
    {
        var analyzer = new MigrationAnalyzer();
        var finding = Assert.Single(analyzer.AnalyzeContent("001.sql", sql, MigrationFileKind.TSqlScript), f => f.RuleId == ruleId);
        var copy = Assert.Single(ExpandContractPlanner.BuildPlanForFinding(finding).Phases, p => p.Example.StartsWith("UPDATE", StringComparison.Ordinal));

        Assert.DoesNotContain("IS NULL", copy.Example);
        Assert.Contains("EXCEPT", copy.Example);
        // The advice has to pass the tool's own check for an update without a filter, and be SQL that ScriptDom reads.
        Assert.DoesNotContain(analyzer.AnalyzeContent("002.sql", copy.Example, MigrationFileKind.TSqlScript), f => f.RuleId is "SMG010" or "SMG016");
    }
}
