using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using RenameDemo;
using RenameDemo.Migrations;

IAppVersion v1 = new V1(), v2 = new V2(), v3 = new V3(), v4 = new V4();

Console.WriteLine("1. Rename the column in one step");
var direct = new Shop("direct.db");
direct.Migrate(new DirectMigrations(direct.Database), "RenamePhone");
var directWorks = direct.RunTogether(v1, v4);

Console.WriteLine();
Console.WriteLine("2. Rename it in small steps");
var safe = new Shop("safe.db");
safe.Migrate(new SafeMigrations(safe.Database), "AddPhoneNumber");
var safeWorks = safe.RunTogether(v1, v2);
safe.Migrate(new SafeMigrations(safe.Database), "CopyPhone");
safeWorks &= safe.RunTogether(v2, v3);
safeWorks &= safe.RunTogether(v3, v4);
safe.Migrate(new SafeMigrations(safe.Database), "DropPhone");
safeWorks &= safe.RunTogether(v4, v4);

Console.WriteLine();
Console.WriteLine($"One step:    {(directWorks ? "worked" : "broke the version that was still running")}");
Console.WriteLine($"Small steps: {(safeWorks ? "worked the whole way, no phone number lost" : "BROKE")}");
return !directWorks && safeWorks ? 0 : 1;

/// <summary>A shop with three customers, created by v1.</summary>
class Shop
{
    private readonly Dictionary<int, string> _lastSaved = [];
    private int _calls;

    public Shop(string file)
    {
        var path = Path.Combine(AppContext.BaseDirectory, file);
        File.Delete(path);
        Database = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        new V1().CreateDatabase(Database);
        for (var id = 1; id <= 3; id++)
            Save(new V1(), id);
    }

    public string Database { get; }

    public void Migrate(DbContext migrations, string name)
    {
        using (migrations)
            migrations.Database.Migrate(name);
        Console.WriteLine($"   migration {name}");
    }

    /// <summary>Both versions serve requests at once, like in the middle of a deployment.</summary>
    public bool RunTogether(IAppVersion older, IAppVersion newer)
    {
        var label = older.Name == newer.Name ? $"{newer.Name} only" : $"{older.Name} and {newer.Name}";
        try
        {
            foreach (var id in _lastSaved.Keys.ToList())
            {
                // Data nobody touched since the last step, then a change from each side.
                Check(older, id);
                Check(newer, id);
                Save(newer, id);
                Check(older, id);
                Save(older, id);
                Check(newer, id);
            }

            // Customer 1 is left as the newer version saved it, 2 and 3 as the older one did.
            Save(newer, 1);
            Save(newer, _lastSaved.Count + 1);
            Check(older, _lastSaved.Count);
            Console.WriteLine($"   running {label,-10} ok");
            return true;
        }
        catch (Exception e)
        {
            Console.WriteLine($"   running {label,-10} FAILED: {(e.InnerException ?? e).Message}");
            return false;
        }
    }

    private void Save(IAppVersion app, int id)
    {
        var phone = $"+91 90000 {++_calls:00000}";
        app.Save(Database, id, phone);
        _lastSaved[id] = phone;
    }

    private void Check(IAppVersion app, int id)
    {
        var phone = app.Read(Database, id);
        if (phone != _lastSaved[id])
            throw new InvalidOperationException($"{app.Name} read '{phone}' for customer {id}, but '{_lastSaved[id]}' was saved");
    }
}
