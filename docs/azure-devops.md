# Using SqlMigrationGuard in Azure DevOps

This checks the migrations in every pull request and stops the merge if one has an error. It doesn't need a database or a connection string.

## 1. Add the pipeline

Create `azure-pipelines-sqlguard.yml` in your repository:

```yaml
trigger: none # pull requests only, see step 2

pool:
  vmImage: ubuntu-latest

steps:
- checkout: self
  fetchDepth: 0 # needed to compare with the target branch

- task: UseDotNet@2
  inputs:
    packageType: sdk
    version: 10.0.x

- script: dotnet tool install SqlMigrationGuard --tool-path "$(Agent.TempDirectory)/sqlguard"
  displayName: Install SqlMigrationGuard

- bash: |
    guard="$AGENT_TEMPDIRECTORY/sqlguard/sqlguard"
    report="$AGENT_TEMPDIRECTORY/sqlguard.md"
    target="origin/${SYSTEM_PULLREQUEST_TARGETBRANCH#refs/heads/}"
    result=0
    "$guard" scan . --diff-base "$target" --format markdown --output "$report" || result=$?
    if [ -f "$report" ]; then
      cat "$report"
      echo "##vso[task.uploadsummary]$report"
    fi
    exit $result
  displayName: Check migrations
  condition: and(succeeded(), eq(variables['Build.Reason'], 'PullRequest'))
```

Then create a pipeline from it: **Pipelines > New pipeline > Azure Repos Git > your repository > Existing Azure Pipelines YAML file**.

## 2. Run it on pull requests

Azure Repos ignores `pr:` in the YAML file, so this part is set on the branch:

1. Go to **Project settings > Repositories > your repository > Policies**.
2. Under **Branch policies**, pick your main branch.
3. Under **Build validation**, add the pipeline and keep it **Required**.

If your code is on GitHub and only the build runs in Azure Pipelines, skip this step and add `pr: [main]` to the file.

## What you get

- Only migrations added or changed in the pull request are checked.
- An error fails the build, and a required build blocks the merge.
- The report is in the build log and in the build summary.
- It doesn't post comments on the pull request. That works only on GitHub.

## Common changes

**Fail on warnings too:** add `--fail-on warning` to the scan command.

**Only report, never block:** add `--fail-on none`. This is a good way to start.

**SQL Server only:** add `--dialect sqlserver`, or put `"dialect": "sqlserver"` in [`.sqlguard.json`](https://github.com/pratikcghag/SqlMigrationGuard#configuration-sqlguardjson).

**Allow one risky change you have checked:** add a comment above it.

```csharp
// sqlguard-ignore: SMG002 -- nothing has read this column since v2.4
migrationBuilder.DropColumn(name: "LegacyCode", table: "Orders");
```

## If it doesn't work

**`ambiguous argument 'origin/main': unknown revision`**
The build only downloaded the latest commit. Check that `fetchDepth: 0` is there.

**The check step is skipped**
It only runs for pull requests. A manual run skips it.

**`Scanned 0 file(s)`**
The pull request has no migrations in it, so there was nothing to check.

Something else? [Open an issue](https://github.com/pratikcghag/SqlMigrationGuard/issues).
