# SqlMigrationGuard (`sqlguard`)

[![CI](https://github.com/pratikghag1089/SqlMigrationGuard/actions/workflows/ci.yml/badge.svg)](https://github.com/pratikghag1089/SqlMigrationGuard/actions/workflows/ci.yml)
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

### Build & Install as a `.NET` Global Tool
```bash
dotnet pack src/SqlMigrationGuard.Cli/SqlMigrationGuard.Cli.csproj -c Release -o ./artifacts
dotnet tool install --global --add-source ./artifacts SqlMigrationGuard

# Now run anywhere:
sqlguard scan ./Migrations --format markdown --fail-on error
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
- `scan_migration_path` — Scan a file or directory of migrations
- `analyze_migration_snippet` — Analyze a raw EF Core C# or T-SQL snippet before writing it
- `list_safety_rules` — Return the built-in `SMG001`–`SMG008` catalog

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

## Built-In Safety Rules

| Rule | Severity | What It Catches |
| :--- | :--- | :--- |
| `SMG001` | **Error** | Destructive `DROP TABLE` / `DropTable(...)` in forward migration |
| `SMG002` | **Error** | Destructive `DROP COLUMN` / `DropColumn(...)` breaking rolling deploys |
| `SMG003` | **Error** | `TRUNCATE TABLE` in migration script |
| `SMG004` | **Error** | Non-nullable column added without `defaultValue` / `DEFAULT` |
| `SMG005` | **Warning** | T-SQL `CREATE INDEX` without `WITH (ONLINE = ON)` |
| `SMG006` | **Warning** | `ALTER COLUMN` / `AlterColumn<...>` lock / table-rebuild hazard |
| `SMG007` | **Warning** | EF Core `AddForeignKey(...)` without a matching `CreateIndex(...)` |
| `SMG008` | **Warning** | In-place `RenameTable` / `RenameColumn` / `sp_rename` breaking zero-downtime swaps |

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
