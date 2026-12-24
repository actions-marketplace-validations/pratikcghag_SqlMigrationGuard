# Add SqlMigrationGuard to an existing project

Your project already has migrations, and they have already run in production. You don't want warnings about those. You want to hear about the next one. It doesn't need a database.

## 1. Install it and look

Run this from the root of your repository:

```bash
dotnet tool install -g SqlMigrationGuard
sqlguard scan .
```

```text
SqlMigrationGuard: Scanned 2 migration file(s)
Summary: 1 error(s), 0 warning(s), 0 info

[ERROR] SMG002: Destructive DROP COLUMN detected
  Location:    .\Migrations\20261224105926_DropNotes.cs:13
  Snippet:     migrationBuilder.DropColumn(
  Detail:      Forward migration drops column 'Notes' that running instances may still select.
  Remediation: Remove all application references and deploy first, then drop the column in a subsequent migration.
```

That column is long gone, so there is nothing to fix.

## 2. Accept the old ones

```bash
sqlguard baseline .
```

This writes `.sqlguard.baseline.json`. Commit it. From now on the old findings stay quiet:

```text
SqlMigrationGuard: Scanned 2 migration file(s)
Summary: 0 error(s), 0 warning(s), 0 info (1 historical finding(s) suppressed by baseline)

PASS: No SQL Server / EF Core migration hazards detected.
```

## 3. Try a risky migration

Remove a property from one of your entities and run `dotnet ef migrations add DropLegacyStatus`. Then scan again:

```text
SqlMigrationGuard: Scanned 3 migration file(s)
Summary: 1 error(s), 0 warning(s), 0 info (1 historical finding(s) suppressed by baseline)

[ERROR] SMG002: Destructive DROP COLUMN detected
  Location:    .\Migrations\20261224105936_DropLegacyStatus.cs:13
```

Only the new one shows up, and the exit code is 1, so a build would fail here.

## 4. Decide what to do about it

The version in production still reads `LegacyStatus`. If the migration runs first, every query that loads an order fails until the new version is up.

**Fix it:** ship the code change first and drop the column in a later release. `sqlguard plan .` prints the steps. [Rename a column without downtime](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/rename-a-column.md) shows how to keep the drop out of the first release.

**Or accept it**, for example because you stop the app during updates. Write the reason next to the line:

```csharp
// sqlguard-ignore SMG002: no version in production uses it since 3.2
migrationBuilder.DropColumn(
    name: "LegacyStatus",
    table: "Orders");
```

The next person can see that somebody checked it.

## 5. Check every pull request

On GitHub, this creates the settings file and a workflow:

```bash
sqlguard init --dialect sqlserver --github-action
```

Use `--dialect postgresql` for PostgreSQL. Commit both files. Each pull request that touches a migration now gets checked, and the result is posted as one comment.

- The last step of the workflow uploads the results to GitHub code scanning. If your repository is private and doesn't have code scanning, delete that step and the `security-events` line.
- To block the merge, make the `migration-safety` check required in your branch rules. Remove the `paths:` block from the workflow first. GitHub skips the workflow when no migration changed, and a required check that was skipped this way keeps the pull request waiting.

On Azure DevOps, use the [Azure DevOps guide](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/azure-devops.md).

## If something is too strict

- **One rule doesn't fit your project:** set it to `"warning"`, `"info"` or `"off"` under `rules` in `.sqlguard.json`.
- **One table is critical:** add it to `protectedTables`, and every warning on it becomes an error.
- **A warning is wrong:** please [report it](https://github.com/pratikcghag/SqlMigrationGuard/issues) with the migration, if you can share it.
