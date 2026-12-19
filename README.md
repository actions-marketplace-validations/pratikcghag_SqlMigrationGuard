# SqlMigrationGuard (`sqlguard`)

[![CI](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml/badge.svg)](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/SqlMigrationGuard.svg)](https://www.nuget.org/packages/SqlMigrationGuard)
[![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e.svg)](LICENSE)

**Roslyn + Microsoft ScriptDom AST migration analyzer, Expand-Contract zero-downtime planner, CI gate (SARIF / Markdown / JSON), and MCP server** that catches dangerous **SQL Server, PostgreSQL & EF Core migration hazards** before they lock production tables or break rolling deployments.

![SqlMigrationGuard Demo](docs/demo.gif)

---

## What's New in v2.0.0

- **Real AST Parsing (Roslyn + Microsoft ScriptDom):**
  - Parses T-SQL via `Microsoft.SqlServer.TransactSql.ScriptDom` (zero false positives on comments, string literals, or multi-line DDL) with PostgreSQL-aware support for `CONCURRENTLY` and `RENAME COLUMN`.
  - Parses EF Core C# migrations via Roslyn (`Microsoft.CodeAnalysis.CSharp`), walking `Up(MigrationBuilder)` invocations only and **extracting raw SQL strings from `migrationBuilder.Sql(...)`** to analyze them with ScriptDom.
- **Stateful Schema Context:** Tracks tables and indexes created earlier in the same migration so `NOT NULL` on a brand-new table or an FK indexed in the same migration never triggers false positives.
- **Expand-Contract Zero-Downtime Planner (`sqlguard plan`):** Generates copy-ready 3-phase **Expand -> Backfill -> Contract** plans for every detected hazard.
- **1-Command Setup (`sqlguard init --github-action`):** Scaffolds `.sqlguard.json` and `.github/workflows/sqlguard.yml` (PR diff + SARIF Code Scanning gate).
- **18 Built-in Rules (`SMG001`–`SMG018`) + 6 MCP Tools** (added `plan_safe_migration` and `explain_rule`).

---

## Quickstart

### Install Globally from NuGet.org
```bash
dotnet tool install --global SqlMigrationGuard

# 1-command repo setup (.sqlguard.json + GitHub Actions SARIF workflow):
sqlguard init --dialect sqlserver --github-action

# Scan a folder:
sqlguard scan ./Migrations --format markdown --fail-on error

# Scan ONLY newly added/modified migrations in a PR (ideal for legacy repos):
sqlguard scan . --diff-base origin/main --format sarif --output sqlguard.sarif --fail-on error

# Generate zero-downtime Expand-Contract remediation plans:
sqlguard plan ./Migrations --format markdown
```

### Run Locally on Included Samples
```bash
dotnet run --project src/SqlMigrationGuard.Cli -- scan samples
dotnet run --project src/SqlMigrationGuard.Cli -- plan samples
```

### Configuration (`.sqlguard.json`)
Drop a `.sqlguard.json` in your repo root (auto-discovered, or pass `--config`):
```json
{
  "dialect": "sqlserver",
  "excludePaths": ["LegacyMigrations/", "Archive/"],
  "rules": {
    "SMG005": "error",
    "SMG013": "off"
  }
}
```

### Use as an MCP Server (Claude Code / Cursor / AI Agents)
`sqlguard mcp` starts a standard JSON-RPC 2.0 stdio MCP server exposing 6 tools:
- `scan_migration_path` — Scan a file or directory of migrations (respects `.sqlguard.json`)
- `scan_git_diff` — Scan only newly added/modified migrations vs a git base ref (e.g. `origin/main`)
- `analyze_migration_snippet` — Analyze a raw EF Core C# or SQL snippet (`sqlserver` / `postgresql`)
- `plan_safe_migration` — Generate step-by-step zero-downtime Expand-Backfill-Contract plans for a migration snippet
- `explain_rule` — Return detailed docs and Expand-Contract phases for a specific rule ID (e.g. `SMG004`)
- `list_safety_rules` — Return all 18 built-in rules (`SMG001`–`SMG018`)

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

## Built-In Safety Rules (18 AST-Backed Rules)

| Rule | Severity | Dialect | What It Catches |
| :--- | :--- | :--- | :--- |
| `SMG001` | **Error** | All | Destructive `DROP TABLE` / `DropTable(...)` in forward migration |
| `SMG002` | **Error** | All | Destructive `DROP COLUMN` / `DropColumn(...)` breaking rolling deploys |
| `SMG003` | **Error** | All | `TRUNCATE TABLE` in migration script or `migrationBuilder.Sql(...)` |
| `SMG004` | **Error** | All | Non-nullable column added without `defaultValue` / `DEFAULT` (context-aware: skips newly created tables) |
| `SMG005` | **Warning** | SQL Server | T-SQL `CREATE INDEX` without `WITH (ONLINE = ON)` |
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

### Inline & File-Level Suppressions
Suppress a specific rule on the line above, inline, or at the top of a file:
```sql
-- sqlguard-ignore-file SMG001: archival cleanup migration
-- sqlguard-ignore SMG004: backfilled table
```
```csharp
// sqlguard-ignore: SMG002 (phase 3 of expand-contract)
migrationBuilder.DropColumn(name: "DeprecatedCode", table: "Orders");
```

---

## Contributing

Want to add new AST rules or PostgreSQL/MySQL dialect packs? Check [CONTRIBUTING.md](CONTRIBUTING.md) — PRs are very welcome!
