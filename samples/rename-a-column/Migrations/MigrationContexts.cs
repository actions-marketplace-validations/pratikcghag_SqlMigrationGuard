using Microsoft.EntityFrameworkCore;

namespace RenameDemo.Migrations;

/// <summary>Runs the migrations in the Direct folder.</summary>
class DirectMigrations(string database) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(database);
}

/// <summary>Runs the migrations in the Safe folder.</summary>
class SafeMigrations(string database) : DbContext
{
    protected override void OnConfiguring(DbContextOptionsBuilder options) => options.UseSqlite(database);
}
