# Contributing to SqlMigrationGuard

Contributions are very welcome — especially new SQL Server / EF Core production safety rules (`SMG009+`) and edge-case tests!

## Adding a New Safety Rule

1. Implement `IMigrationRule` in `src/SqlMigrationGuard.Core/Rules/RuleCatalog.cs` (or a dedicated class under `Rules/`).
2. Register your rule in `RuleCatalog.All`.
3. Add positive (hazard detected) and negative (safe pattern + `Down()` + `sqlguard-ignore`) unit tests in `tests/SqlMigrationGuard.Tests/`.
4. Run `dotnet test --configuration Release` to verify all tests pass.

## Good First Rule Ideas
- Detect `sp_executesql` dynamic DDL inside migrations
- Detect missing `WHERE` clause in `UPDATE` / `DELETE` data-fix scripts
- Detect `NVARCHAR(MAX)` key columns in index definitions
- Support PostgreSQL (`CREATE INDEX CONCURRENTLY`) rule pack
