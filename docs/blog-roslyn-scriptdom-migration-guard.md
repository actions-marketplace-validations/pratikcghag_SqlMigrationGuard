---
title: "How I Built an EF Core & SQL Server Migration Safety Gate with Roslyn and Microsoft ScriptDom"
published: false
description: "Why regex migration linters fail on real EF Core codebases, how combining Roslyn with Microsoft ScriptDom catches hidden migrationBuilder.Sql() hazards, and how to wire it into CI and Claude Code via MCP."
tags: dotnet, efcore, sqlserver, devops
canonical_url: https://github.com/pratikcghag/SqlMigrationGuard
---

After 11 years of shipping enterprise `.NET` and SQL Server systems, the nastiest production incidents I have seen almost never came from C# logic bugs. They came from a 4-line database migration that passed every local test against an empty database and then locked a 20M-row table during a rolling deploy.

The usual suspects:
- `DropColumn` while old App Service / Kubernetes pods are still querying that column
- `AddColumn(..., nullable: false)` without a default value
- `CREATE INDEX` without `WITH (ONLINE = ON)` (SQL Server) or `CONCURRENTLY` (PostgreSQL)
- Raw `migrationBuilder.Sql("TRUNCATE TABLE ...")` or `UPDATE` without a `WHERE` clause hiding inside an otherwise innocent EF Core migration

Rails has `strong_migrations`. PostgreSQL has `squawk`. `.NET` / EF Core had no dedicated open-source equivalent — so I built **[SqlMigrationGuard](https://github.com/pratikcghag/SqlMigrationGuard)** (`dotnet tool install -g SqlMigrationGuard`).

## Why Regex Isn't Enough

Version 1 started with regex patterns, and it immediately ran into the three classic false-positive / false-negative traps:

1. **String literals and comments:** An `INSERT INTO ReleaseNotes VALUES ('Do not DROP TABLE')` looks like a `DROP TABLE` to naive regex.
2. **Embedded raw SQL in EF Core:** `migrationBuilder.Sql(...)` is an escape hatch where EF Core stops reasoning about your schema — and where the most dangerous statements hide.
3. **No schema context:** Adding a `NOT NULL` column to a table you *just created 5 lines earlier* is completely safe. Adding a foreign key when an earlier migration already indexed that column shouldn't cry wolf.

## The Architecture: Roslyn + Microsoft ScriptDom + Stateful Timeline

In v4.0, the core engine combines two official Microsoft parsers with a native Roslyn IDE Analyzer (`SqlMigrationGuard.Analyzers`):

### 1. Roslyn (`Microsoft.CodeAnalysis.CSharp`) for EF Core `.cs` Migrations
Instead of scanning raw C# text, `RoslynEfCoreAnalyzer` parses the syntax tree, locates `protected override void Up(MigrationBuilder ...)` (automatically ignoring `Down()` rollbacks and `.Designer.cs` snapshots), and walks every `InvocationExpressionSyntax`:
- Tracks `CreateTable(...)` and `CreateIndex(...)` in the current migration
- Inspects named arguments on `AddColumn<T>`, `AlterColumn<T>`, `AddForeignKey`, `DropColumn`, `DropTable`, `DropIndex`, and `RenameColumn`
- **Extracts constant string literals from `migrationBuilder.Sql(...)`** (including verbatim `@"..."` and raw `"""..."""` strings) and passes them straight into the SQL AST parser with exact C# line mapping

### 2. Microsoft ScriptDom (`Microsoft.SqlServer.TransactSql.ScriptDom`) for T-SQL
`TSqlAstAnalyzer` runs `TSql160Parser` and visits real AST nodes (`DropTableStatement`, `AlterTableAddTableElementStatement`, `CreateIndexStatement`, `UpdateStatement`, `DeleteStatement`, `ExecuteStatement`, `CreateViewStatement`, `PredicateSetStatement`, `GeneralSetCommand`). That gives exact line numbers, zero false positives on string literals, and clean detection of missing `WITH (ONLINE = ON)`, `WITH NOCHECK`, `SET XACT_ABORT ON`, `SET LOCK_TIMEOUT`, and unbatched `UPDATE`/`DELETE` statements.

### 3. Cross-Migration Stateful Schema Timeline
When scanning a `Migrations/` folder, `MigrationAnalyzer` sorts files chronologically and feeds a `SchemaTimeline` from one migration to the next:
- If `001_create_orders.sql` creates `IX_Orders_CustomerId`, then `002_add_fk.sql` won't false-positive on `SMG007` (unindexed foreign key).
- If `005_add_idx.sql` creates a duplicate index on `Orders(CustomerId)`, `SMG019` flags it and points straight to `001_create_orders.sql`.

## Zero-Downtime Expand-Contract Planning, IDE Analyzer & MCP Integration

Flagging an error is half the job — showing the safe rewrite is what actually helps teams ship faster.

- **In your IDE & `dotnet build` (`SqlMigrationGuard.Analyzers`):** Install `dotnet add package SqlMigrationGuard.Analyzers` to get real-time squiggles on `MigrationBuilder` calls in Visual Studio, Rider, and VS Code, plus a `Ctrl+.` CodeFix to annotate reviewed exceptions.
- **Brownfield repos (`sqlguard baseline`):** On a 5-year-old ERP with 300+ legacy migrations, run `sqlguard baseline ./Migrations` to fingerprint existing history into `.sqlguard.baseline.json` so Day-1 CI goes green while every new migration is strictly gated.
- **Engine & Table Governance (`.sqlguard.json`):** Set `engineEdition` (`azure-sql`, `sqlserver-standard`, `postgresql-16`) so Standard Edition never gets told to use unsupported `ONLINE = ON`, and set `protectedTables: ["Orders", "Users"]` to escalate warnings on hot tables into blocking errors.
- **AI Agents (`sqlguard mcp`):** Exposes 7 local JSON-RPC 2.0 stdio tools (registered on the Official MCP Registry as `io.github.pratikcghag/sqlmigrationguard`) so Claude Code, Cursor, or Copilot can lint and rewrite a generated migration *before* you commit.

## Try It Live or in 30 Seconds

Test it right in your browser (zero install) with the interactive playground: **[pratikcghag.github.io/SqlMigrationGuard](https://pratikcghag.github.io/SqlMigrationGuard/#playground)**

```bash
# 1. Real-time IDE squiggles in Visual Studio / Rider / VS Code:
dotnet add package SqlMigrationGuard.Analyzers

# 2. Global CLI + 10-second legacy baseline:
dotnet tool install -g SqlMigrationGuard
sqlguard baseline ./Migrations
sqlguard scan . --diff-base origin/main
sqlguard plan ./Migrations
```

Or drop the sticky PR-comment GitHub Action into any `.NET` repo:

```yaml
- uses: pratikcghag/SqlMigrationGuard@v4
  with:
    path: .
    diff-base: origin/${{ github.base_ref }}
    engine-edition: azure-sql
    comment-on-pr: 'true'
    upload-sarif: 'true'
```

- **GitHub:** https://github.com/pratikcghag/SqlMigrationGuard
- **NuGet CLI (.NET 8 / 9 / 10+):** https://www.nuget.org/packages/SqlMigrationGuard
- **NuGet Roslyn Analyzer:** https://www.nuget.org/packages/SqlMigrationGuard.Analyzers
- **Interactive Playground & 20-Rule Docs:** https://pratikcghag.github.io/SqlMigrationGuard/

What migration footgun has bitten your team the hardest in production? Drop it in the comments — happy to add it as `SMG021`!
