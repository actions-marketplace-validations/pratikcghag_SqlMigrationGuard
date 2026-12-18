# SqlMigrationGuard (`sqlguard`)

[![CI](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml/badge.svg)](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/SqlMigrationGuard.svg)](https://www.nuget.org/packages/SqlMigrationGuard)
[![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e.svg)](LICENSE)

**Zero-dependency static analyzer, CI gate (SARIF / Markdown / JSON), and MCP server** that catches dangerous **SQL Server & EF Core migration hazards** before they lock production tables or break zero-downtime deployments.

![SqlMigrationGuard Demo](docs/demo.gif)

---

## Why SqlMigrationGuard?

Every enterprise `.NET` + SQL Server team eventually gets burned by a "simple" migration that:
- Drops a column still queried by live instances during a rolling deploy or Azure App Service staging slot swap
- Adds a `NOT NULL` column without a default on a populated table
- Runs `CREATE INDEX` offline (blocking writes on a 50M-row table)
- Adds a foreign key without a matching index

`sqlguard` scans your **EF Core migrations (`Up()` only — ignoring `Down()` rollbacks and `.Designer.cs` snapshots)** and **T-SQL `.sql` scripts** locally, in GitHub Actions CI, or directly inside **Claude Code / Cursor** via its built-in **Model Context Protocol (MCP)** stdio server.

---

## Quickstart

### Run Locally on Included Samples
```bash
dotnet run --project src/SqlMigrationGuard.Cli -- scan samples
```

### Install Globally from NuGet.org
```bash
dotnet tool install --global SqlMigrationGuard

# Scan a folder:
sqlguard scan ./Migrations --format markdown --fail-on error

# Scan ONLY newly added/modified migrations in a PR (ideal for legacy repos):
sqlguard scan . --diff-base origin/main --format markdown --fail-on error

# Filter by dialect (sqlserver | postgresql | all):
sqlguard scan ./Migrations --dialect postgresql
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

### Use in GitHub Actions (Code Scanning SARIF)
```yaml
- name: Scan EF Core & SQL Migrations
  run: |
    sqlguard scan ./src --format sarif --output migration-guard.sarif --fail-on error
- uses: github/codeql-action/upload-sarif@v3
  if: always()
  with:
    sarif_file: migration-guard.sarif
```

### Use as an MCP Server (Claude Code / Cursor / AI Agents)
`sqlguard mcp` starts a standard JSON-RPC 2.0 stdio MCP server exposing:
- `scan_migration_path` — Scan a file or directory of migrations (respects `.sqlguard.json`)
- `scan_git_diff` — Scan only newly added/modified migrations vs a git base ref (e.g. `origin/main`)
- `analyze_migration_snippet` — Analyze a raw EF Core C# or SQL snippet (`sqlserver` / `postgresql`)
- `list_safety_rules` — Return all 13 built-in rules (`SMG001`–`SMG013`)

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

## Built-In Safety Rules (13 Rules)

| Rule | Severity | Dialect | What It Catches |
| :--- | :--- | :--- | :--- |
| `SMG001` | **Error** | All | Destructive `DROP TABLE` / `DropTable(...)` in forward migration |
| `SMG002` | **Error** | All | Destructive `DROP COLUMN` / `DropColumn(...)` breaking rolling deploys |
| `SMG003` | **Error** | All | `TRUNCATE TABLE` in migration script |
| `SMG004` | **Error** | All | Non-nullable column added without `defaultValue` / `DEFAULT` |
| `SMG005` | **Warning** | SQL Server | T-SQL `CREATE INDEX` without `WITH (ONLINE = ON)` |
| `SMG006` | **Warning** | All | `ALTER COLUMN` / `AlterColumn<...>` lock / table-rebuild hazard |
| `SMG007` | **Warning** | All | EF Core `AddForeignKey(...)` without a matching `CreateIndex(...)` |
| `SMG008` | **Warning** | All | In-place `RenameTable` / `RenameColumn` / `sp_rename` breaking zero-downtime swaps |
| `SMG009` | **Warning** | PostgreSQL | PostgreSQL `CREATE INDEX` without `CONCURRENTLY` |
| `SMG010` | **Error** | All | Unbounded `UPDATE` or `DELETE` without a `WHERE` clause |
| `SMG011` | **Warning** | SQL Server | `ALTER TABLE ADD CONSTRAINT` without `WITH NOCHECK` (table-scan lock) |
| `SMG012` | **Warning** | SQL Server | Dynamic SQL (`sp_executesql` / `EXEC(...)`) hiding schema mutations |
| `SMG013` | **Info** | SQL Server | Multi-statement transactional T-SQL script missing `SET XACT_ABORT ON` |

### Inline Suppressions
When a destructive change is intentional (e.g., Phase 2 of expand-and-contract), suppress a specific rule on the line above or inline:
```csharp
// sqlguard-ignore: SMG002
migrationBuilder.DropColumn(name: "DeprecatedCode", table: "Orders");
```

---

## Contributing

Want to add `SMG009+` or PostgreSQL rules? Check [CONTRIBUTING.md](CONTRIBUTING.md) — PRs are very welcome!

---

## Author

Built by **[Pratik C. Ghag](https://www.linkedin.com/in/pratik-ghag/)** — Technical Lead · Enterprise .NET, Blazor, SQL Server & Azure.
