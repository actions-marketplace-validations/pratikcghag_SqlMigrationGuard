<!-- mcp-name: io.github.pratikcghag/sqlmigrationguard -->
# SqlMigrationGuard (`sqlguard`)

[![CI](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml/badge.svg)](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/SqlMigrationGuard.svg)](https://www.nuget.org/packages/SqlMigrationGuard)
[![NuGet Downloads](https://img.shields.io/nuget/dt/SqlMigrationGuard.svg)](https://www.nuget.org/packages/SqlMigrationGuard)
[![.NET 8 | 9 | 10+](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010%2B-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e.svg)](LICENSE)

**Roslyn + Microsoft ScriptDom AST migration safety analyzer, native IDE Roslyn Analyzer + CodeFix, brownfield baseline engine, Expand-Contract zero-downtime planner, CI gate (SARIF / Sticky PR Comment / HTML), and MCP server** that catches dangerous **SQL Server, PostgreSQL & EF Core migration hazards** before they lock production tables or break rolling deployments.

![SqlMigrationGuard Demo](docs/demo.gif)

---

## What's New in v4.0.0 ("Enterprise & IDE Standard")

- **Native Roslyn IDE Analyzer & Lightbulb CodeFix (`SqlMigrationGuard.Analyzers`):** Real-time squiggles (`SMG001`–`SMG020`) directly inside **Visual Studio, JetBrains Rider, VS Code C# Dev Kit, and `dotnet build`** whenever `dotnet ef migrations add` generates a risky migration—complete with a `Ctrl+.` CodeFix to annotate reviewed exceptions (`// sqlguard-ignore: SMG004`).
- **Brownfield Enterprise Onboarding (`sqlguard baseline`):** Adopt on 5-year-old repositories with hundreds of historical migrations in 10 seconds. `sqlguard baseline ./Migrations` fingerprints existing legacy findings into `.sqlguard.baseline.json` so Day-1 CI goes green while every new or modified migration is strictly gated.
- **Engine-Edition Smarts & Protected Core Tables (`.sqlguard.json`):**
  - `engineEdition`: Tailors diagnostics to `azure-sql`, `sqlserver-enterprise`, `sqlserver-standard` (never recommends `ONLINE = ON` on Standard Edition where it fails!), or `postgresql-16`.
  - `protectedTables`: Automatically escalates warnings (`ALTER COLUMN`, unindexed FKs) to blocking `Error`s on high-traffic core tables (`["Orders", "Invoices", "Users"]`).
- **Sticky Upsert PR Comments (`uses: pratikcghag/SqlMigrationGuard@v4`):** Updates a single sticky PR comment in-place across pushes (zero comment spam), embedding a collapsible **Zero-Downtime Expand-Contract Remediation Plan** and `$GITHUB_STEP_SUMMARY`.
- **Hardened C# 11+ & Timeline AST Engine:** Extracts multi-line raw string literals (`""" ... """`), `const string` SQL variables, and `nameof(...)` inside `Up(MigrationBuilder)`, and evicts dropped tables/indexes across the chronological `SchemaTimeline`.

---

## 3 Ways to Use SqlMigrationGuard

### 1. CLI & Brownfield Baseline (`.NET 8`, `9`, `10+`)
```bash
dotnet tool install --global SqlMigrationGuard

# 1-command repo setup (.sqlguard.json + GitHub Actions sticky PR + SARIF workflow):
sqlguard init --dialect sqlserver --engine azure-sql --github-action

# Brownfield repo? Baseline existing historical migrations so Day-1 CI is green:
sqlguard baseline ./Migrations

# Scan migrations (auto-applies .sqlguard.json and .sqlguard.baseline.json):
sqlguard scan ./Migrations

# Scan ONLY newly added/modified migrations in a PR:
sqlguard scan . --diff-base origin/main --format sarif --output sqlguard.sarif --fail-on error

# Generate step-by-step zero-downtime Expand-Contract remediation plans:
sqlguard plan ./Migrations
```

### 2. Reusable GitHub Action (Sticky PR Comment + GitHub Code Scanning SARIF)
```yaml
- uses: pratikcghag/SqlMigrationGuard@v4
  with:
    path: ./src
    diff-base: origin/${{ github.base_ref }}
    engine-edition: azure-sql
    comment-on-pr: true
    upload-sarif: true
```

### 3. Real-Time IDE & `dotnet build` Roslyn Analyzer (`SqlMigrationGuard.Analyzers`)
Add the Roslyn analyzer to your EF Core migrations project (or `Directory.Build.props`):
```xml
<PackageReference Include="SqlMigrationGuard.Analyzers" Version="4.0.0" PrivateAssets="all" />
```

### 4. AI Coding Agents via Model Context Protocol (`sqlguard mcp`)
Registered on the Official MCP Registry (`io.github.pratikcghag/sqlmigrationguard`). Exposes **7 read/baseline tools** over JSON-RPC 2.0 stdio:
- `scan_migration_path` — Scan a file or directory (respects `.sqlguard.json` & `.sqlguard.baseline.json`)
- `scan_git_diff` — Scan only newly added/modified migrations vs a git base ref (e.g. `origin/main`)
- `analyze_migration_snippet` — Analyze raw EF Core C# or SQL with `engineEdition` and `protectedTables` policies
- `plan_safe_migration` — Generate step-by-step zero-downtime Expand-Backfill-Contract plans
- `create_migration_baseline` — Snapshot legacy migration findings into `.sqlguard.baseline.json`
- `explain_rule` — Return detailed docs and Expand-Contract phases for `SMG001`–`SMG020`
- `list_safety_rules` — List all 20 AST-backed safety rules

```json
{
  "mcpServers": {
    "sql-migration-guard": {
      "command": "sqlguard",
      "args": ["mcp"]
    }
  }
}
```

---

## Enterprise Configuration (`.sqlguard.json`)
Drop a `.sqlguard.json` in your repo root (auto-discovered, or pass `--config`):
```json
{
  "dialect": "sqlserver",
  "engineEdition": "azure-sql",
  "protectedTables": ["Orders", "LedgerEntries", "Users"],
  "excludePaths": ["Migrations/Archive", "TestData"],
  "rules": {
    "SMG005": "error",
    "SMG013": "off"
  }
}
```

---

## Built-In Safety Rules (20 AST-Backed Rules)

Full searchable catalog: **[pratikcghag.github.io/SqlMigrationGuard](https://pratikcghag.github.io/SqlMigrationGuard/)**

| Rule | Severity | Dialect | What It Catches |
| :--- | :--- | :--- | :--- |
| `SMG001` | **Error** | All | Destructive `DROP TABLE` / `DropTable(...)` in forward migration |
| `SMG002` | **Error** | All | Destructive `DROP COLUMN` / `DropColumn(...)` breaking rolling deploys |
| `SMG003` | **Error** | All | `TRUNCATE TABLE` in migration script or `migrationBuilder.Sql(...)` |
| `SMG004` | **Error** | All | Non-nullable column added without `defaultValue` / `DEFAULT` (skips newly created tables) |
| `SMG005` | **Warning** | SQL Server | T-SQL `CREATE INDEX` without `WITH (ONLINE = ON)` (edition-aware for Standard vs Azure/Enterprise) |
| `SMG006` | **Warning** | All | `ALTER COLUMN` / `AlterColumn<...>` lock / table-rebuild hazard |
| `SMG007` | **Warning** | All | Foreign key added without a matching index on the FK column(s) |
| `SMG008` | **Warning** | All | In-place `RenameTable` / `RenameColumn` / `sp_rename` breaking zero-downtime swaps |
| `SMG009` | **Warning** | PostgreSQL | PostgreSQL `CREATE INDEX` without `CONCURRENTLY` |
| `SMG010` | **Error** | All | Unbounded `UPDATE` or `DELETE` without a `WHERE` clause |
| `SMG011` | **Warning** | SQL Server | `ALTER TABLE ADD CONSTRAINT` without `WITH NOCHECK` (table-scan lock) |
| `SMG012` | **Warning** | SQL Server | Dynamic SQL (`sp_executesql` / `EXEC(...)`) hiding schema mutations |
| `SMG013` | **Info** | SQL Server | Multi-statement transactional T-SQL script missing `SET XACT_ABORT ON` |
| `SMG014` | **Info** | SQL Server | Transactional DDL script missing `SET LOCK_TIMEOUT` blocking-chain guard |
| `SMG015` | **Warning** | All | `DROP INDEX` / `DropIndex(...)` without `ONLINE = ON` / `CONCURRENTLY` |
| `SMG016` | **Warning** | All | Unbatched `UPDATE` / `DELETE` backfill without `TOP` / batch limit |
| `SMG017` | **Info** | All | Unbounded `NVARCHAR(MAX)` / `VARCHAR(MAX)` column added |
| `SMG018` | **Warning** | All | `SELECT *` inside `CREATE VIEW` or `INSERT ... SELECT` |
| `SMG019` | **Warning** | All | Duplicate / redundant index on same table and columns across migrations |
| `SMG020` | **Warning** | All | `CREATE TABLE` missing `PRIMARY KEY` (heap table / replication hazard) |

### Inline & File-Level Suppressions
Suppress a specific rule on the line above, inline, or at the top of a file (or press `Ctrl+.` in Visual Studio / Rider with `SqlMigrationGuard.Analyzers`):
```sql
-- sqlguard-ignore-file SMG001: archival cleanup migration
-- sqlguard-ignore SMG004: backfilled table
```
```csharp
// sqlguard-ignore: SMG002 -- reviewed for zero-downtime rollout
migrationBuilder.DropColumn(name: "DeprecatedCode", table: "Orders");
```

---

## Contributing

Want to add new AST rules or dialect packs? Check [CONTRIBUTING.md](CONTRIBUTING.md) — PRs are very welcome!
