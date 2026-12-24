using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RenameDemo.Migrations.Safe;

[DbContext(typeof(SafeMigrations))]
[Migration("20270111090000_CopyPhone")]
public class CopyPhone : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Compares the values instead of looking for NULL: v1 may have changed Phone after v2 filled both columns.
        // sqlguard-ignore SMG016: three rows in this demo, copy a big table in batches
        migrationBuilder.Sql("UPDATE Customers SET PhoneNumber = Phone WHERE PhoneNumber IS NOT Phone;");
    }
}
