using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace RenameDemo.Migrations.Safe;

[DbContext(typeof(SafeMigrations))]
[Migration("20270104090000_AddPhoneNumber")]
public class AddPhoneNumber : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(name: "PhoneNumber", table: "Customers", type: "TEXT", nullable: true);
    }
}
