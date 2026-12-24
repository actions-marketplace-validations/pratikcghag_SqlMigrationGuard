# Rename a column: one step or small steps

Runs an old and a new version of the same small app side by side while a column is renamed, first in one step and then in small steps.

```bash
dotnet run
```

Needs the .NET 10 SDK. It uses SQLite and creates two small database files in the `bin` folder.

The four versions of the app are in `AppVersions.cs`, the migrations are in `Migrations`. The [guide](../../docs/rename-a-column.md) explains each step.

Things to try:

- In `CopyPhone`, change the filter to `WHERE PhoneNumber IS NULL`. v3 then reads an old phone number.
- In `Program.cs`, run `v1` together with `v3` instead of `v2`. v3 finds an empty phone number.
