namespace SqlMigrationGuard.Core.Parsing;

/// <summary>
/// Tracks evolving schema state chronologically across multiple migration files in a repository
/// (tables, indexes, and index column signatures) to eliminate cross-file false positives
/// and detect duplicate/redundant indexes across migrations.
/// </summary>
public sealed class SchemaTimeline
{
    public HashSet<string> KnownTables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> IndexedColumns { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> IndexSignatures { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsColumnIndexed(string? tableName, string? columnName)
    {
        var col = ParsedMigration.NormalizeIdentifier(columnName);
        if (string.IsNullOrEmpty(col)) return false;
        var tbl = ParsedMigration.NormalizeIdentifier(tableName);
        if (!string.IsNullOrEmpty(tbl) && IndexedColumns.Contains($"{tbl}.{col}"))
            return true;
        return IndexedColumns.Contains(col);
    }

    public string? FindDuplicateIndexSource(string? tableName, IReadOnlyList<string> columns)
    {
        var sig = BuildIndexSignature(tableName, columns);
        if (string.IsNullOrEmpty(sig)) return null;
        return IndexSignatures.TryGetValue(sig, out var existing) ? existing : null;
    }

    public void RecordMigration(string filePath, ParsedMigration parsed)
    {
        foreach (var tbl in parsed.CreatedTables)
            KnownTables.Add(tbl);

        foreach (var idx in parsed.IndexedColumns)
            IndexedColumns.Add(idx);

        var fileName = Path.GetFileName(filePath);
        foreach (var idx in parsed.CreateIndexes)
        {
            var sig = BuildIndexSignature(idx.TableName, idx.Columns);
            if (!string.IsNullOrEmpty(sig))
            {
                IndexSignatures.TryAdd(sig, $"{fileName}:{idx.LineNumber}");
            }
        }
    }

    public static string BuildIndexSignature(string? tableName, IReadOnlyList<string> columns)
    {
        var tbl = ParsedMigration.NormalizeIdentifier(tableName);
        if (string.IsNullOrEmpty(tbl) || columns.Count == 0)
            return string.Empty;

        var normCols = columns
            .Select(ParsedMigration.NormalizeIdentifier)
            .Where(c => !string.IsNullOrEmpty(c))
            .ToArray();

        return normCols.Length == 0
            ? string.Empty
            : $"{tbl}({string.Join(",", normCols)})";
    }
}
