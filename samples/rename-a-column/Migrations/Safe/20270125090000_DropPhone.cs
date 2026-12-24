using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RenameDemo.Migrations.Safe;

[DbContext(typeof(SafeMigrations))]
[Migration("20270125090000_DropPhone")]
public partial class DropPhone : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // sqlguard-ignore SMG002: no running version uses Phone since v4
        migrationBuilder.DropColumn(name: "Phone", table: "Customers");
    }
}
