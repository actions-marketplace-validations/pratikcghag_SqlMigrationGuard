using Microsoft.EntityFrameworkCore;

namespace RenameDemo.Migrations.Safe;

// EF Core writes this file for you. SQLite needs it here, because it drops a column by rebuilding the table.
public partial class DropPhone
{
    protected override void BuildTargetModel(ModelBuilder modelBuilder) =>
        modelBuilder.Entity("Customer", customer =>
        {
            customer.Property<int>("Id").ValueGeneratedOnAdd().HasColumnType("INTEGER");
            customer.Property<string>("PhoneNumber").HasColumnType("TEXT");
            customer.HasKey("Id");
            customer.ToTable("Customers");
        });
}
