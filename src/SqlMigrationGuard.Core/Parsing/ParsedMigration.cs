namespace SqlMigrationGuard.Core.Parsing;

public sealed record CreateTableOp(string TableName, bool HasPrimaryKey, int LineNumber, bool FromEmbeddedSql = false);
public sealed record DropTableOp(string TableName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record DropColumnOp(string? TableName, string? ColumnName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record DropIndexOp(string? IndexName, string? TableName, bool IsOnlineOrConcurrent, int LineNumber, bool FromEmbeddedSql = false);
public sealed record TruncateTableOp(string TableName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record AddColumnOp(string TableName, string ColumnName, bool IsNotNull, bool HasDefaultOrIdentity, bool IsUnboundedMax, int LineNumber, bool FromEmbeddedSql = false);
public sealed record AlterColumnOp(string? TableName, string? ColumnName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record CreateIndexOp(string? IndexName, string? TableName, IReadOnlyList<string> Columns, bool HasOnlineOn, bool HasConcurrently, bool IsTSqlSyntax, int LineNumber, bool FromEmbeddedSql = false, bool IsPostgreSqlSyntax = false, bool ReplacesExisting = false);
public sealed record AddForeignKeyOp(string? TableName, IReadOnlyList<string> Columns, int LineNumber, bool FromEmbeddedSql = false);
public sealed record RenameOp(string Kind, string? Target, int LineNumber, bool FromEmbeddedSql = false);
public sealed record AddConstraintOp(string? TableName, bool IsWithNoCheck, bool IsPrimaryKeyOrDefault, int LineNumber, bool FromEmbeddedSql = false);
public sealed record MutationOp(string Verb, string? TableName, bool HasWhereClause, bool HasBatchLimit, int LineNumber, bool FromEmbeddedSql = false);
public sealed record DynamicSqlOp(string Form, int LineNumber, bool FromEmbeddedSql = false);
public sealed record SelectStarOp(string Context, int LineNumber, bool FromEmbeddedSql = false);

/// <summary>
/// Unified AST-extracted representation of a migration file (EF Core C# via Roslyn, T-SQL via ScriptDom,
/// plus stateful schema context tracking tables and indexes created within the same migration).
/// </summary>
public sealed class ParsedMigration
{
    public HashSet<string> CreatedTables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> CreatedTableLines { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> IndexedColumns { get; } = new(StringComparer.OrdinalIgnoreCase);

    public List<CreateTableOp> CreateTables { get; } = [];
    public List<DropTableOp> DropTables { get; } = [];
    public List<DropColumnOp> DropColumns { get; } = [];
    public List<DropIndexOp> DropIndexes { get; } = [];
    public List<TruncateTableOp> TruncateTables { get; } = [];
    public List<AddColumnOp> AddColumns { get; } = [];
    public List<AlterColumnOp> AlterColumns { get; } = [];
    public List<CreateIndexOp> CreateIndexes { get; } = [];
    public List<AddForeignKeyOp> AddForeignKeys { get; } = [];
    public List<RenameOp> Renames { get; } = [];
    public List<AddConstraintOp> AddConstraints { get; } = [];
    public List<MutationOp> Mutations { get; } = [];
    public List<DynamicSqlOp> DynamicSqlCalls { get; } = [];
    public List<SelectStarOp> SelectStars { get; } = [];

    public bool HasBeginTransaction { get; set; }
    public bool HasXactAbortOn { get; set; }
    public bool HasLockTimeout { get; set; }
    public int DdlStatementCount { get; set; }
    public int FirstDdlLineNumber { get; set; }
    public bool UsedAstParser { get; set; }
    public SchemaTimeline? PriorTimeline { get; set; }

    public void RecordCreatedTable(string? tableName, int lineNumber)
    {
        var norm = NormalizeIdentifier(tableName);
        if (string.IsNullOrEmpty(norm)) return;
        CreatedTables.Add(norm);
        if (!CreatedTableLines.ContainsKey(norm))
            CreatedTableLines.Add(norm, lineNumber);
    }

    public bool WasTableCreatedEarlier(string? tableName, int currentLine)
    {
        var norm = NormalizeIdentifier(tableName);
        return !string.IsNullOrEmpty(norm)
            && CreatedTableLines.TryGetValue(norm, out var createdLine)
            && createdLine <= currentLine;
    }

    public void RecordIndexedColumn(string? tableName, string? columnName)
    {
        var col = NormalizeIdentifier(columnName);
        if (string.IsNullOrEmpty(col)) return;
        var tbl = NormalizeIdentifier(tableName);
        IndexedColumns.Add(col);
        if (!string.IsNullOrEmpty(tbl))
            IndexedColumns.Add($"{tbl}.{col}");
    }

    /// <summary>
    /// Records the index behind a primary key or unique constraint. Only the leading column can be searched
    /// on its own, and names like "Id" repeat in every table, so the column is never recorded without its table.
    /// </summary>
    public void RecordKey(string? tableName, IEnumerable<string?> columns)
    {
        var tbl = NormalizeIdentifier(tableName);
        var leading = NormalizeIdentifier(columns.FirstOrDefault());
        if (!string.IsNullOrEmpty(tbl) && !string.IsNullOrEmpty(leading))
            IndexedColumns.Add($"{tbl}.{leading}");
    }

    public bool IsColumnIndexed(string? tableName, string? columnName)
    {
        var col = NormalizeIdentifier(columnName);
        if (string.IsNullOrEmpty(col)) return false;
        var tbl = NormalizeIdentifier(tableName);
        if (!string.IsNullOrEmpty(tbl) && IndexedColumns.Contains($"{tbl}.{col}"))
            return true;
        if (IndexedColumns.Contains(col))
            return true;
        return PriorTimeline?.IsColumnIndexed(tableName, columnName) == true;
    }

    public void RecordDdl(int lineNumber)
    {
        DdlStatementCount++;
        if (FirstDdlLineNumber == 0 || lineNumber < FirstDdlLineNumber)
            FirstDdlLineNumber = lineNumber;
    }

    public void MergeFromEmbeddedSql(ParsedMigration embedded, int csharpBaseLine)
    {
        int MapLine(int sqlLine) => csharpBaseLine + Math.Max(0, sqlLine - 1);

        foreach (var created in embedded.CreatedTableLines)
            RecordCreatedTable(created.Key, MapLine(created.Value));
        foreach (var idx in embedded.IndexedColumns)
            IndexedColumns.Add(idx);

        CreateTables.AddRange(embedded.CreateTables.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        DropTables.AddRange(embedded.DropTables.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        DropColumns.AddRange(embedded.DropColumns.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        DropIndexes.AddRange(embedded.DropIndexes.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        TruncateTables.AddRange(embedded.TruncateTables.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        AddColumns.AddRange(embedded.AddColumns.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        AlterColumns.AddRange(embedded.AlterColumns.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        CreateIndexes.AddRange(embedded.CreateIndexes.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        AddForeignKeys.AddRange(embedded.AddForeignKeys.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        Renames.AddRange(embedded.Renames.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        AddConstraints.AddRange(embedded.AddConstraints.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        Mutations.AddRange(embedded.Mutations.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        DynamicSqlCalls.AddRange(embedded.DynamicSqlCalls.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));
        SelectStars.AddRange(embedded.SelectStars.Select(x => x with { LineNumber = MapLine(x.LineNumber), FromEmbeddedSql = true }));

        HasBeginTransaction |= embedded.HasBeginTransaction;
        HasXactAbortOn |= embedded.HasXactAbortOn;
        HasLockTimeout |= embedded.HasLockTimeout;
        DdlStatementCount += embedded.DdlStatementCount;
        if (embedded.FirstDdlLineNumber > 0)
        {
            var mapped = MapLine(embedded.FirstDdlLineNumber);
            if (FirstDdlLineNumber == 0 || mapped < FirstDdlLineNumber)
                FirstDdlLineNumber = mapped;
        }
    }

    /// <summary>Copies over operations found on lines where this migration has none of the same kind.</summary>
    internal void MergeMissingFrom(ParsedMigration other)
    {
        foreach (var created in other.CreatedTableLines)
            RecordCreatedTable(created.Key, created.Value);
        foreach (var column in other.IndexedColumns)
            IndexedColumns.Add(column);

        AddMissing(CreateTables, other.CreateTables, x => x.LineNumber);
        AddMissing(DropTables, other.DropTables, x => x.LineNumber);
        AddMissing(DropColumns, other.DropColumns, x => x.LineNumber);
        AddMissing(DropIndexes, other.DropIndexes, x => x.LineNumber);
        AddMissing(TruncateTables, other.TruncateTables, x => x.LineNumber);
        AddMissing(AddColumns, other.AddColumns, x => x.LineNumber);
        AddMissing(AlterColumns, other.AlterColumns, x => x.LineNumber);
        AddMissing(CreateIndexes, other.CreateIndexes, x => x.LineNumber);
        AddMissing(AddForeignKeys, other.AddForeignKeys, x => x.LineNumber);
        AddMissing(Renames, other.Renames, x => x.LineNumber);
        AddMissing(AddConstraints, other.AddConstraints, x => x.LineNumber);
        AddMissing(Mutations, other.Mutations, x => x.LineNumber);
        AddMissing(SelectStars, other.SelectStars, x => x.LineNumber);

        HasLockTimeout |= other.HasLockTimeout;
        DdlStatementCount = Math.Max(DdlStatementCount, other.DdlStatementCount);
        if (other.FirstDdlLineNumber > 0 && (FirstDdlLineNumber == 0 || other.FirstDdlLineNumber < FirstDdlLineNumber))
            FirstDdlLineNumber = other.FirstDdlLineNumber;
    }

    /// <summary>Forgets every operation on the tables that match.</summary>
    internal void RemoveOperationsOn(Func<string?, bool> matches)
    {
        var removedDdl = CreateTables.RemoveAll(x => matches(x.TableName))
            + DropTables.RemoveAll(x => matches(x.TableName))
            + TruncateTables.RemoveAll(x => matches(x.TableName))
            + CreateIndexes.RemoveAll(x => matches(x.TableName))
            + DropIndexes.RemoveAll(x => matches(x.TableName))
            + AlterColumns.RemoveAll(x => matches(x.TableName));
        DdlStatementCount = Math.Max(0, DdlStatementCount - removedDdl);

        DropColumns.RemoveAll(x => matches(x.TableName));
        AddColumns.RemoveAll(x => matches(x.TableName));
        AddForeignKeys.RemoveAll(x => matches(x.TableName));
        AddConstraints.RemoveAll(x => matches(x.TableName));
        Mutations.RemoveAll(x => matches(x.TableName));
    }

    private static void AddMissing<T>(List<T> target, List<T> candidates, Func<T, int> line)
    {
        var knownLines = new HashSet<int>(target.Select(line));
        target.AddRange(candidates.Where(c => !knownLines.Contains(line(c))));
    }

    public static string NormalizeIdentifier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var cleaned = raw!.Trim().Replace("[", "").Replace("]", "").Replace("\"", "").Replace("`", "");
        var lastDot = cleaned.LastIndexOf('.');
        return lastDot >= 0 && lastDot + 1 < cleaned.Length
            ? cleaned.Substring(lastDot + 1)
            : cleaned;
    }
}
