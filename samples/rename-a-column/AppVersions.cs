using Microsoft.EntityFrameworkCore;

namespace RenameDemo;

// Each version is the same app at a different release. Two of them run side by side during every deployment.

/// <summary>In production today. Knows only the old column.</summary>
class V1 : AppVersion<V1.Customer>
{
    public class Customer { public int Id { get; set; } public string? Phone { get; set; } }

    protected override void SetPhone(Customer c, string phone) => c.Phone = phone;
    protected override string? GetPhone(Customer c) => c.Phone;
}

/// <summary>Writes both columns, still reads the old one.</summary>
class V2 : AppVersion<V2.Customer>
{
    public class Customer { public int Id { get; set; } public string? Phone { get; set; } public string? PhoneNumber { get; set; } }

    protected override void SetPhone(Customer c, string phone) => c.Phone = c.PhoneNumber = phone;
    protected override string? GetPhone(Customer c) => c.Phone;
}

/// <summary>Reads the new column, still writes both.</summary>
class V3 : AppVersion<V3.Customer>
{
    public class Customer { public int Id { get; set; } public string? Phone { get; set; } public string? PhoneNumber { get; set; } }

    protected override void SetPhone(Customer c, string phone) => c.Phone = c.PhoneNumber = phone;
    protected override string? GetPhone(Customer c) => c.PhoneNumber;
}

/// <summary>Knows only the new column.</summary>
class V4 : AppVersion<V4.Customer>
{
    public class Customer { public int Id { get; set; } public string? PhoneNumber { get; set; } }

    protected override void SetPhone(Customer c, string phone) => c.PhoneNumber = phone;
    protected override string? GetPhone(Customer c) => c.PhoneNumber;
}

interface IAppVersion
{
    string Name { get; }
    void Save(string database, int id, string phone);
    string? Read(string database, int id);
}

abstract class AppVersion<TCustomer> : IAppVersion where TCustomer : class, new()
{
    public string Name => GetType().Name.ToLowerInvariant();

    protected abstract void SetPhone(TCustomer customer, string phone);
    protected abstract string? GetPhone(TCustomer customer);

    public void CreateDatabase(string database)
    {
        using var db = new ShopContext(database);
        db.Database.EnsureCreated();
    }

    public void Save(string database, int id, string phone)
    {
        using var db = new ShopContext(database);
        var customer = db.Customers.Find(id);
        if (customer is null)
        {
            customer = new TCustomer();
            db.Entry(customer).Property("Id").CurrentValue = id;
            db.Add(customer);
        }

        SetPhone(customer, phone);
        db.SaveChanges();
    }

    public string? Read(string database, int id)
    {
        using var db = new ShopContext(database);
        return GetPhone(db.Customers.Find(id)!);
    }

    private sealed class ShopContext(string database) : DbContext
    {
        public DbSet<TCustomer> Customers => Set<TCustomer>();

        protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(database);

        protected override void OnModelCreating(ModelBuilder model) => model.Entity<TCustomer>().ToTable("Customers");
    }
}
