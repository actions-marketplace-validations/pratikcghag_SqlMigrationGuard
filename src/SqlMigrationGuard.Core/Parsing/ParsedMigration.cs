namespace SqlMigrationGuard.Core.Parsing;

public sealed record CreateTableOp(string TableName, bool HasPrimaryKey, int LineNumber, bool FromEmbeddedSql = false);
public sealed record DropTableOp(string TableName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record DropColumnOp(string? TableName, string? ColumnName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record DropIndexOp(string? IndexName, string? TableName, bool IsOnlineOrConcurrent, int LineNumber, bool FromEmbeddedSql = false);
public sealed record TruncateTableOp(string TableName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record AddColumnOp(string TableName, string ColumnName, bool IsNotNull, bool HasDefaultOrIdentity, bool IsUnboundedMax, int LineNumber, bool FromEmbeddedSql = false);
public sealed record AlterColumnOp(string? TableName, string? ColumnName, int LineNumber, bool FromEmbeddedSql = false);
public sealed record CreateIndexOp(string? IndexName, string? TableName, IReadOnlyList<string> Columns, bool HasOnlineOn, bool HasConcurrently, bool IsClusteredOrNonClusteredExplicit, int LineNumber, bool FromEmbeddedSql = false);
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
        CreatedTableLines.TryAdd(norm, lineNumber);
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

        foreach (var (tbl, line) in embedded.CreatedTableLines)
            RecordCreatedTable(tbl, MapLine(line));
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

    public static string NormalizeIdentifier(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var cleaned = raw.Trim().Replace("[", "").Replace("]", "").Replace("\"", "").Replace("`", "");
        var lastDot = cleaned.LastIndexOf('.');
        return lastDot >= 0 && lastDot + 1 < cleaned.Length
            ? cleaned[(lastDot + 1)..]
            : cleaned;
    }
}
