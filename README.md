<!-- mcp-name: io.github.pratikcghag/sqlmigrationguard -->
# SqlMigrationGuard

[![CI](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml/badge.svg)](https://github.com/pratikcghag/SqlMigrationGuard/actions/workflows/ci.yml)
[![NuGet CLI](https://img.shields.io/nuget/v/SqlMigrationGuard.svg?label=NuGet%20CLI)](https://www.nuget.org/packages/SqlMigrationGuard)
[![NuGet Analyzer](https://img.shields.io/nuget/v/SqlMigrationGuard.Analyzers.svg?label=Roslyn%20Analyzer)](https://www.nuget.org/packages/SqlMigrationGuard.Analyzers)
[![NuGet Downloads](https://img.shields.io/nuget/dt/SqlMigrationGuard.svg)](https://www.nuget.org/packages/SqlMigrationGuard)
[![.NET 8 | 9 | 10+](https://img.shields.io/badge/.NET-8%20%7C%209%20%7C%2010%2B-512BD4)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-22c55e.svg)](LICENSE)

**Catch EF Core and SQL migrations that lock production tables or break zero-downtime deployments, before they merge.**

No live database connection. No connection strings in CI. C# is parsed with **Roslyn** and T-SQL with **Microsoft ScriptDom**, so comments, strings and multi-line statements are read correctly.

[**Rule Docs**](https://pratikcghag.github.io/SqlMigrationGuard/) · [**NuGet (`SqlMigrationGuard`)**](https://www.nuget.org/packages/SqlMigrationGuard) · [**Roslyn Analyzer (`SqlMigrationGuard.Analyzers`)**](https://www.nuget.org/packages/SqlMigrationGuard.Analyzers) · [**GitHub Action**](https://github.com/marketplace/actions/sqlmigrationguard) · [**`llms.txt` (AI Spec)**](https://pratikcghag.github.io/SqlMigrationGuard/llms.txt)

[![A migration with 4 risks, and SqlMigrationGuard reporting each one on the pull request](https://raw.githubusercontent.com/pratikcghag/SqlMigrationGuard/main/docs/pull-request.gif)](https://github.com/pratikcghag/sqlmigrationguard-demo/pull/1)

**[Open the example pull request](https://github.com/pratikcghag/sqlmigrationguard-demo/pull/1)** to see the failed check and the warning on each line, without installing anything.

---

## Why Teams Use This

A migration that passes local testing on 50 rows can cause an outage on a 50M-row production table:

```csharp
// Looks harmless in code review, breaks production on deploy:
protected override void Up(MigrationBuilder migrationBuilder)
{
    // 1. Breaks active blue/green pods still reading LegacyStatus (SMG002)
    migrationBuilder.DropColumn(name: "LegacyStatus", table: "Orders");

    // 2. Fails or locks populated tables without a default + batched backfill (SMG004)
    migrationBuilder.AddColumn<string>(name: "TenantCode", table: "Orders", nullable: false);

    // 3. Blocks concurrent writes during offline index build (SMG005)
    migrationBuilder.Sql("CREATE INDEX IX_Orders_CreatedAt ON dbo.Orders (CreatedAtUtc);");
}
```

**SqlMigrationGuard** flags all 3 hazards automatically in your **IDE**, in **GitHub Actions**, or inside your **AI coding agent**, and generates the exact **Expand-Backfill-Contract** zero-downtime SQL plan to ship the change safely.

---

## Checked on Real Projects

Version 4.1.0 was run over 3,008 migration files from 18 open-source .NET projects, including Bitwarden, Jellyfin, ABP and eShop. The first run raised 7,519 warnings, and more than half were false alarms: it compared migrations for different databases with each other, and it treated SQL inside stored procedures as if the migration ran it. Those are fixed, and the same files now raise 3,024.

80 of the remaining warnings were then picked at random and read next to the code. 79 were right. The other was a PostgreSQL warning on a SQL Server script, which `--dialect sqlserver` avoids.

One of the findings is a foreign key without an index in BTCPay Server's setup script. The project later [added that index](https://github.com/btcpayserver/btcpayserver/commit/bfddac82591a127ce486e1eb569df6433b795c7f) because deleting a webhook could time out.

A warning is a prompt to check, not proof of a bug. The [method, projects and commits](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/real-projects.md) are listed so you can repeat it.

---

## Guides

- [Add it to an existing project](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/existing-project.md): from the first scan to a check on every pull request
- [Rename a column in EF Core without downtime](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/rename-a-column.md), with a [demo you can run](https://github.com/pratikcghag/SqlMigrationGuard/tree/main/samples/rename-a-column)
- [Use it in Azure DevOps](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/azure-devops.md)

---

## Pick Your Setup (30 Seconds)

### 1. In Your IDE & `dotnet build` (Roslyn Analyzer + Lightbulb CodeFix)
Get real-time red/yellow squiggles in **Visual Studio, Rider, and VS Code** the moment `dotnet ef migrations add` scaffolds a risky migration, plus a `Ctrl+.` CodeFix to insert reviewed `// sqlguard-ignore` suppressions:

```bash
dotnet add package SqlMigrationGuard.Analyzers
```

**Adding it to an existing project?** It also checks your old migrations, so a column dropped years ago can fail the build. Turn it down for the migrations you already shipped in `.editorconfig`, and new ones are still checked:

```ini
# Migrations from 2025 and earlier have already run
[Migrations/{2023,2024,2025}*.cs]
dotnet_analyzer_diagnostic.severity = suggestion
```

The analyzer covers 15 of the 20 rules. `SMG009`, `SMG011`, `SMG013`, `SMG014` and `SMG016` run in the CLI, GitHub Action and MCP server only.

### 2. From the Terminal (`.NET` Global CLI)
```bash
dotnet tool install -g SqlMigrationGuard

# Scan your migrations folder:
sqlguard scan ./Migrations

# Scan ONLY migrations changed in your current branch/PR:
sqlguard scan . --diff-base origin/main

# Generate step-by-step zero-downtime Expand-Contract SQL plans:
sqlguard plan ./Migrations
```

With the .NET 10 SDK you can try it once without installing anything:

```bash
dnx SqlMigrationGuard scan ./Migrations
```

### 3. In GitHub Actions (Sticky PR Comment + Code Scanning SARIF)
Updates **one sticky PR comment in-place** across commits (no comment spam) with a collapsible Expand-Contract fix plan:

```yaml
- uses: pratikcghag/SqlMigrationGuard@v4
  with:
    path: .
    diff-base: origin/${{ github.base_ref }}
    engine-edition: azure-sql
    comment-on-pr: 'true'
    upload-sarif: 'true'
```
*(Or run `sqlguard init --dialect sqlserver --github-action` to scaffold `.sqlguard.json` and `.github/workflows/sqlguard.yml` in one command.)*

### 4. In Azure DevOps
Runs on every pull request and blocks the merge when a migration has an error. See the [Azure DevOps guide](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/azure-devops.md).

### 5. Inside AI Coding Agents (Claude Code, Cursor, VS Code Copilot)
`sqlguard mcp` runs a local JSON-RPC 2.0 `stdio` Model Context Protocol server (`io.github.pratikcghag/sqlmigrationguard` on the Official MCP Registry) with zero credentials or network calls:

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

<details>
<summary><strong>7 MCP Tools Available to AI Agents</strong></summary>

| MCP Tool | Purpose | Required Args |
| :--- | :--- | :--- |
| `scan_migration_path` | Scan a migration file or directory (honors `.sqlguard.json` & `.sqlguard.baseline.json`) | `path` |
| `scan_git_diff` | Scan only added/modified migrations compared against a git ref (`origin/main`) | *(optional `repoPath`, `diffBase`)* |
| `analyze_migration_snippet` | Statically analyze an EF Core C# or raw SQL snippet in memory | `code` *(optional `kind`, `dialect`, `engineEdition`, `protectedTables`)* |
| `plan_safe_migration` | Generate step-by-step Expand-Backfill-Contract remediation SQL for a snippet | `code` |
| `create_migration_baseline` | Fingerprint existing legacy hazards into `.sqlguard.baseline.json` | `path` |
| `explain_rule` | Return full documentation and Expand-Contract phases for `SMG001`–`SMG020` | `ruleId` |
| `list_safety_rules` | Return all 20 rules with severities and dialects | *(none)* |

</details>

---

## Already Have 200+ Legacy Migrations? (10-Second Onboarding)

Don't rewrite 5 years of historical migrations that already ran in production. Baseline them once, from the root of your repository:

```bash
sqlguard baseline .
```

This creates `.sqlguard.baseline.json` with SHA-256 fingerprints of existing historical findings. Commit it to Git:
- **Day-1 CI goes green immediately** (existing migrations are baselined).
- **Every new migration** is checked against all 20 rules.

The baseline is for the CLI and the GitHub Action. For the IDE analyzer, use the `.editorconfig` setting above.

---

## Configuration (`.sqlguard.json`)

Optional, and auto-discovered from your repo root (with full JSON Schema autocomplete in VS Code, Visual Studio, and Rider):

```json
{
  "$schema": "https://pratikcghag.github.io/SqlMigrationGuard/schema.json",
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

- **`dialect`:** `"all"` (default), `"sqlserver"` or `"postgresql"`. With `"all"`, a folder name such as `App.SqlServer`, `Postgres` or `Storage.Sqlite` decides which database rules run. Set it when your folders don't say.
- **`engineEdition`:** `"azure-sql"`, `"sqlserver-enterprise"`, `"sqlserver-standard"` (automatically avoids recommending `WITH (ONLINE = ON)` on Standard Edition where SQL Server rejects it), or `"postgresql-16"`.
- **`protectedTables`:** Automatically escalates `Warning` / `Info` hazards (`ALTER COLUMN`, unindexed FKs) to blocking `Error`s on high-traffic core tables.
- **Undo scripts:** `x.down.sql`, `down.sql` and Flyway `U2__x.sql` are skipped, like `Down()` in EF Core. To check one, scan that file by name.
- **Inline & file suppressions:** Annotate reviewed exceptions directly in C# or SQL:
  ```csharp
  // sqlguard-ignore: SMG002 -- column unreferenced since release v2.4
  migrationBuilder.DropColumn(name: "LegacyCode", table: "Orders");
  ```
  ```sql
  -- sqlguard-ignore SMG005: scheduled maintenance window
  CREATE INDEX IX_Invoices_IssuedAt ON dbo.Invoices (IssuedAtUtc);
  ```

---

## All 20 Safety Rules

Interactive filter & full remediation guides: **[pratikcghag.github.io/SqlMigrationGuard](https://pratikcghag.github.io/SqlMigrationGuard/)**

| Rule | Default | Dialect | Hazard Detected |
| :--- | :--- | :--- | :--- |
| `SMG001` | **Error** | All | Destructive `DROP TABLE` / `DropTable(...)` in forward migration |
| `SMG002` | **Error** | All | Destructive `DROP COLUMN` / `DropColumn(...)` breaking rolling deploys |
| `SMG003` | **Error** | All | `TRUNCATE TABLE` in migration script or `migrationBuilder.Sql(...)` |
| `SMG004` | **Error** | All | Non-nullable column added without `defaultValue` / `DEFAULT` *(skips tables created in the same migration)* |
| `SMG005` | **Warning** | SQL Server | `CREATE INDEX` in SQL without `WITH (ONLINE = ON)` *(edition-aware for Standard vs Azure/Enterprise; EF Core's own `CreateIndex(...)` is not reported)* |
| `SMG006` | **Warning** | All | `ALTER COLUMN` / `AlterColumn<...>` table-rebuild & Sch-M lock hazard *(skips EF Core changes known to be quick on SQL Server and PostgreSQL)* |
| `SMG007` | **Warning** | All | Foreign key added without a matching index *(cross-migration timeline aware)* |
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
| `SMG019` | **Warning** | All | Duplicate / redundant index on same table and columns, across the migrations in a folder |
| `SMG020` | **Warning** | All | `CREATE TABLE` missing `PRIMARY KEY` (SQL Server heap / PostgreSQL replication hazard) |

---

## How It Reads Your SQL

| Input | Parsed with |
| :--- | :--- |
| EF Core C# migrations | Roslyn syntax tree, `Up()` only |
| T-SQL, in `.sql` files or `migrationBuilder.Sql(...)` | Microsoft ScriptDom |
| PostgreSQL syntax that ScriptDom rejects (`ADD COLUMN`, `CASCADE`, `CONCURRENTLY`, `::` casts) | A built-in tokenizer and statement scanner |

The PostgreSQL scanner understands the statements the rules need. It is not a full PostgreSQL parser and does not look inside `DO $$ ... $$` blocks. SQL built at runtime, such as strings assembled from variables, cannot be checked statically.

Found a miss or a false alarm? Please [open an issue](https://github.com/pratikcghag/SqlMigrationGuard/issues) with the SQL.

---

## CLI Reference

```text
sqlguard scan <path>       [--diff-base <git-ref>] [--config <file>] [--baseline <file> | --no-baseline]
                           [--dialect all|sqlserver|postgresql] [--engine <edition>]
                           [--format text|json|markdown|pr-comment|sarif|html] [--fail-on error|warning|none] [-o <file>]
sqlguard baseline <path>   [-o .sqlguard.baseline.json] [--config <file>] [--dialect <d>] [--engine <e>]
sqlguard plan <path>       [--diff-base <git-ref>] [--format markdown|json]
sqlguard init              [--dialect all|sqlserver|postgresql] [--engine <edition>] [--github-action] [--force]
sqlguard rules             Print all 20 rules with severities and remediation guidance
sqlguard mcp               Start JSON-RPC 2.0 stdio Model Context Protocol server
```

## Contributing & License

Contributions for new rules and dialect checks are welcome, see [CONTRIBUTING.md](CONTRIBUTING.md). Licensed under the [MIT License](LICENSE).
