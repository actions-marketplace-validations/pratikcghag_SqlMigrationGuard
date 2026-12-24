# Rename a column in EF Core without downtime

You rename a property, EF Core writes a one-line migration, and it works on your machine. In production it breaks the app for as long as the deployment takes, because the old version is still running and still asks for the old column.

This guide shows a way that keeps both versions working. There is a [small demo](https://github.com/pratikcghag/SqlMigrationGuard/tree/main/samples/rename-a-column) you can run yourself. It uses SQLite, so you don't need a database server:

```bash
git clone https://github.com/pratikcghag/SqlMigrationGuard
cd SqlMigrationGuard/samples/rename-a-column
dotnet run
```

```text
1. Rename the column in one step
   migration RenamePhone
   running v1 and v4  FAILED: SQLite Error 1: 'no such column: c.Phone'.

2. Rename it in small steps
   migration AddPhoneNumber
   running v1 and v2  ok
   migration CopyPhone
   running v2 and v3  ok
   running v3 and v4  ok
   migration DropPhone
   running v4 only    ok

One step:    broke the version that was still running
Small steps: worked the whole way, no phone number lost
```

## First, check if you need this

**You only want a better name in C#.** Keep the column and map it. EF Core has nothing to migrate:

```csharp
modelBuilder.Entity<Customer>()
    .Property(c => c.PhoneNumber)
    .HasColumnName("Phone");
```

**You can stop the app for a minute.** Stop it, run the normal rename, start the new version. That is simpler than everything below.

If the app has to stay up and the column really has to change, read on.

## The steps

The example renames `Customers.Phone` to `PhoneNumber`. Each release only has to work next to the one before it.

| Release | Writes | Reads | Migration |
|---|---|---|---|
| v1 (today) | `Phone` | `Phone` | |
| v2 | both | `Phone` | add `PhoneNumber` before deploying |
| v3 | both | `PhoneNumber` | copy the data before deploying |
| v4 | `PhoneNumber` | `PhoneNumber` | |
| later | | | drop `Phone` |

### v2: add the new column and write to both

Add the property next to the old one. EF Core creates a migration that adds a nullable column, which v1 doesn't notice:

```csharp
public string? Phone { get; set; }
public string? PhoneNumber { get; set; }
```

Everywhere the app sets the phone, set both. Keep reading `Phone`: v1 is still running during the deployment and only updates that one.

### v3: copy the data, then read the new column

Wait until no v1 is running. Then copy the rows where the two columns differ:

```sql
WHILE 1 = 1
BEGIN
    UPDATE TOP (5000) dbo.Customers
    SET PhoneNumber = Phone
    WHERE EXISTS (SELECT Phone EXCEPT SELECT PhoneNumber);

    IF @@ROWCOUNT = 0 BREAK;
END
```

Many examples use `WHERE PhoneNumber IS NULL` here. That can lose data. If v2 saves a customer and v1 changes the same customer a moment later, `PhoneNumber` is filled but old, and the copy skips it. Change the copy step in the demo to `IS NULL` and it fails:

```text
running v2 and v3  FAILED: v3 read '+91 90000 00006' for customer 2, but '+91 90000 00007' was saved
```

`EXCEPT` also treats two `NULL`s as equal, so you don't need extra checks for them. It uses the collation of the column, so on most SQL Servers a change from `abc` to `ABC` counts as the same value.

If you run this from a migration, pass `suppressTransaction: true` to `migrationBuilder.Sql(...)`. Otherwise all batches run in one transaction and the locks stay until the end.

Now deploy v3. It reads `PhoneNumber` and still writes both, because v2 is running next to it and reads `Phone`.

### v4: stop using the old column

If `Phone` is `NOT NULL`, first make it nullable or give it a default. v4 won't fill it in.

Remove the `Phone` property. EF Core will create a migration that drops the column, but v3 is still running and needs it. So:

1. Run `dotnet ef migrations add StopUsingPhone` and delete the lines inside `Up` and `Down`. EF Core now knows the property is gone, and the database is unchanged.
2. Deploy v4.

### Later: drop the old column

When no v3 is running, run `dotnet ef migrations add DropPhone`. It will be empty, so add the drop yourself:

```csharp
// sqlguard-ignore SMG002: no running version uses Phone since v4
migrationBuilder.DropColumn(name: "Phone", table: "Customers");
```

After this you can't go back to v3, so give v4 some time first.

## Catch it in review

The one-step rename looks harmless in a pull request. SqlMigrationGuard points it out:

```text
> sqlguard scan ./Migrations

[WARNING] SMG008: In-place rename breaks zero-downtime deployments
  Snippet:     migrationBuilder.RenameColumn(name: "Phone", table: "Customers", newName: "PhoneNumber");
```

It is a warning, so it doesn't fail the build. To make it fail, add this to `.sqlguard.json`:

```json
{
  "rules": { "SMG008": "error" }
}
```

Next: [add SqlMigrationGuard to an existing project](https://github.com/pratikcghag/SqlMigrationGuard/blob/main/docs/existing-project.md).
