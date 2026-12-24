using System.Text.RegularExpressions;
using SqlMigrationGuard.Core.Configuration;

namespace SqlMigrationGuard.Core.Analyzers;

internal enum ScriptEngine
{
    Unknown,
    SqlServer,
    PostgreSql,

    /// <summary>MySQL, MariaDB or SQLite: only the rules for every database apply.</summary>
    Other
}

/// <summary>What the path of a migration says about it, when the content does not.</summary>
internal static class ScriptPath
{
    // golang-migrate and similar: 0001_x.down.sql or down.sql. Flyway: U1.2__x.sql.
    private static readonly Regex UndoFile = new(@"(?:(?:^|\.)(?i:down)|^U\d[\d._]*__.*)\.(?i:sql)$", RegexOptions.CultureInvariant);

    // Order matters: "PostgreSqlServer" and "MySqlServer" must not be read as SQL Server.
    private const string EngineNames =
        @"(?<pg>postgre(?:sql|s)?|npgsql|pgsql)|(?<other>mysql|mariadb|sqlite)|(?<mssql>mssql|sql[-_ ]?server)";

    private static readonly Regex Engine = new(EngineNames, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex EngineSuffix =
        new($@"^(?<script>.+[-_. ])(?:{EngineNames})$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True for a script that only reverts a migration, like Down() in EF Core.</summary>
    public static bool IsUndoScript(string filePath) => UndoFile.IsMatch(Path.GetFileName(filePath));

    public static bool RuleApplies(DatabaseDialect rule, ScriptEngine engine) => engine switch
    {
        ScriptEngine.Unknown => true,
        ScriptEngine.SqlServer => rule is DatabaseDialect.All or DatabaseDialect.SqlServer,
        ScriptEngine.PostgreSql => rule is DatabaseDialect.All or DatabaseDialect.PostgreSql,
        _ => rule is DatabaseDialect.All
    };

    /// <summary>
    /// The database named by the nearest folder. Names above the repository, or above the scanned folder when
    /// there is no repository, are ignored: they depend on where the code was copied to.
    /// </summary>
    public static ScriptEngine EngineOfFolder(string folder, string? scanRoot)
    {
        var repository = FindRepository(folder);
        var top = repository ?? Path.TrimEndingDirectorySeparator(Path.GetFullPath(scanRoot ?? folder));

        for (var dir = folder; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            var isTop = string.Equals(dir, top, StringComparison.OrdinalIgnoreCase);
            if (isTop && repository is not null)
                break;

            var engines = Engine.Matches(Path.GetFileName(dir)).Select(ToEngine).Distinct().ToList();
            if (engines.Count > 0)
                return engines.Count == 1 ? engines[0] : ScriptEngine.Unknown;

            if (isTop)
                break;
        }

        return ScriptEngine.Unknown;
    }

    /// <summary>
    /// The database at the end of a file name, as in add_index_postgres.sql. It counts only when the same script
    /// is there for another database too, because copy_from_mysql.sql is not a script for MySQL.
    /// </summary>
    public static ScriptEngine EngineOfFileName(string filePath)
    {
        var name = EngineSuffix.Match(Path.GetFileNameWithoutExtension(filePath));
        var folder = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!name.Success || !Directory.Exists(folder))
            return ScriptEngine.Unknown;

        var engine = ToEngine(name);
        var hasTwin = Directory.EnumerateFiles(folder, "*" + Path.GetExtension(filePath))
            .Select(f => EngineSuffix.Match(Path.GetFileNameWithoutExtension(f)))
            .Any(m => m.Success
                && m.Groups["script"].Value.Equals(name.Groups["script"].Value, StringComparison.OrdinalIgnoreCase)
                && ToEngine(m) != engine);
        return hasTwin ? engine : ScriptEngine.Unknown;
    }

    private static ScriptEngine ToEngine(Match match) =>
        match.Groups["pg"].Success ? ScriptEngine.PostgreSql
        : match.Groups["mssql"].Success ? ScriptEngine.SqlServer
        : ScriptEngine.Other;

    private static string? FindRepository(string folder)
    {
        for (var dir = folder; dir is not null; dir = Path.GetDirectoryName(dir))
        {
            // A folder in a normal clone, a file in a worktree or submodule.
            if (Path.Exists(Path.Combine(dir, ".git")))
                return dir;
        }

        return null;
    }
}
