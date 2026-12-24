using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RenameDemo.Migrations.Direct;

[DbContext(typeof(DirectMigrations))]
[Migration("20270104090000_RenamePhone")]
public class RenamePhone : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumn(name: "Phone", table: "Customers", newName: "PhoneNumber");
    }
}
