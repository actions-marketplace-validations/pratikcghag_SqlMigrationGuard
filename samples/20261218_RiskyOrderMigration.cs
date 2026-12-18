// Sample risky EF Core migration for testing `sqlguard scan samples`
using Microsoft.EntityFrameworkCore.Migrations;

namespace Samples.Migrations;

public partial class RiskyOrderMigration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "LegacyStatus",
            table: "Orders");

        migrationBuilder.AddColumn<string>(
            name: "CostCenterCode",
            table: "Orders",
            nullable: false);

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_Customers_CustomerId",
            table: "Orders",
            column: "CustomerId",
            principalTable: "Customers",
            principalColumn: "Id");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "CostCenterCode",
            table: "Orders");
    }
}
