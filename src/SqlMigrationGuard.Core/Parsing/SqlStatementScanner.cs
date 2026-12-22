namespace SqlMigrationGuard.Core.Parsing;

/// <summary>
/// Reads the statements ScriptDom cannot, which in practice means PostgreSQL syntax such as
/// ADD COLUMN, CASCADE, CONCURRENTLY and :: casts. It works on tokens and only understands the
/// statement shapes the rules need. It is not a full PostgreSQL parser.
/// </summary>
internal static class SqlStatementScanner
{
    private static readonly HashSet<string> AlterTableVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "ADD", "ALTER", "DROP", "RENAME", "SET", "RESET", "OWNER", "ENABLE", "DISABLE",
        "VALIDATE", "ATTACH", "DETACH", "INHERIT", "NO", "CLUSTER", "REPLICA", "FORCE"
    };

    /// <summary>Adds operations to <paramref name="parsed"/> that ScriptDom did not already find on the same line.</summary>
    public static void Supplement(ParsedMigration parsed, string sql, ISet<string> temporaryTables)
    {
        var found = new ParsedMigration();
        foreach (var statement in SplitStatements(RemoveRoutineBodies(SqlTokenizer.Tokenize(sql))))
            Classify(new Cursor(statement), found, temporaryTables);

        parsed.MergeMissingFrom(found);
    }

    // Defining a procedure, function or trigger does not run the statements inside it, unless the same
    // script goes on to call it.
    private static List<SqlToken> RemoveRoutineBodies(List<SqlToken> tokens)
    {
        var routines = new List<(int Start, int End, string? Name)>();
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!StartsRoutine(tokens, i, out var nameIndex)) continue;
            var end = FindRoutineEnd(tokens, i);
            routines.Add((i, end, ReadNameAt(tokens, nameIndex)));
            i = end;
        }
        if (routines.Count == 0) return tokens;

        var called = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < tokens.Count; i++)
        {
            // MySQL scripts have no batch separator, so a CALL can look like part of the body before it.
            var isCall = tokens[i].IsWord("CALL")
                || ((tokens[i].IsWord("EXEC") || tokens[i].IsWord("EXECUTE")) && !routines.Any(r => i >= r.Start && i <= r.End));
            if (isCall && ReadNameAt(tokens, i + 1) is { } name) called.Add(name);
        }

        var kept = new List<SqlToken>();
        var position = 0;
        foreach (var (start, end, name) in routines)
        {
            kept.AddRange(tokens.GetRange(position, start - position));
            position = Math.Min(end + 1, tokens.Count);
            if (name is null || !called.Contains(name)) continue;

            var body = tokens.FindIndex(start, position - start, t => t.IsWord("BEGIN") || t.IsWord("AS"));
            if (body < 0) continue;
            if (body + 1 < position && tokens[body].IsWord("AS") && tokens[body + 1].IsWord("BEGIN")) body++;
            kept.Add(new SqlToken(SqlTokenKind.Symbol, ";", tokens[body].Line, 0, false));
            kept.AddRange(tokens.GetRange(body + 1, position - body - 1));
        }
        kept.AddRange(tokens.GetRange(position, tokens.Count - position));
        return kept;
    }

    // PostgreSQL keeps the body in one quoted string, so the definition ends at the next semicolon.
    // T-SQL bodies contain semicolons of their own and run to the end of the batch.
    private static int FindRoutineEnd(List<SqlToken> tokens, int start)
    {
        var end = tokens.FindIndex(start, t => t.IsSymbol(';'));
        if (end < 0) end = tokens.Count - 1;
        var definition = new Cursor(tokens.GetRange(start, end - start + 1));
        if (definition.Contains("LANGUAGE") || definition.Contains("EXECUTE", "FUNCTION") || definition.Contains("EXECUTE", "PROCEDURE"))
            return end;

        for (var i = start; i < tokens.Count; i++)
        {
            if (IsBatchSeparator(tokens, i)) return i;
        }
        return tokens.Count - 1;
    }

    private static string? ReadNameAt(List<SqlToken> tokens, int index) =>
        index < tokens.Count ? new Cursor(tokens.GetRange(index, Math.Min(5, tokens.Count - index))).ReadName() : null;

    private static bool StartsRoutine(List<SqlToken> tokens, int index, out int nameIndex)
    {
        nameIndex = -1;
        if (!tokens[index].IsWord("CREATE") && !tokens[index].IsWord("ALTER")) return false;
        var next = index + 1;
        if (next + 1 < tokens.Count && tokens[next].IsWord("OR") && (tokens[next + 1].IsWord("REPLACE") || tokens[next + 1].IsWord("ALTER"))) next += 2;
        if (next < tokens.Count && tokens[next].IsWord("CONSTRAINT")) next++;
        nameIndex = next + 1;
        return next < tokens.Count
            && (tokens[next].IsWord("PROCEDURE") || tokens[next].IsWord("PROC") || tokens[next].IsWord("FUNCTION") || tokens[next].IsWord("TRIGGER"));
    }

    private static bool IsBatchSeparator(List<SqlToken> tokens, int index) =>
        tokens[index].StartsLine && tokens[index].IsWord("GO") && (index + 1 == tokens.Count || tokens[index + 1].StartsLine);

    private static IEnumerable<List<SqlToken>> SplitStatements(List<SqlToken> tokens)
    {
        var current = new List<SqlToken>();
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var next = i + 1 < tokens.Count ? tokens[i + 1] : null;
            var isGo = IsBatchSeparator(tokens, i);

            if (token.IsSymbol(';') || isGo || StartsUnterminatedStatement(token, next))
            {
                if (current.Count > 0) yield return current;
                current = new List<SqlToken>();
                if (token.IsSymbol(';') || isGo) continue;
            }
            current.Add(token);
        }
        if (current.Count > 0) yield return current;
    }

    // T-SQL scripts often leave out semicolons, so DDL at the start of a line also begins a new statement.
    private static bool StartsUnterminatedStatement(SqlToken token, SqlToken? next)
    {
        if (!token.StartsLine || token.Depth > 0 || next is null) return false;
        if (token.IsWord("TRUNCATE")) return next.IsWord("TABLE");
        if (!token.IsWord("CREATE") && !token.IsWord("ALTER") && !token.IsWord("DROP")) return false;
        return next.IsWord("TABLE") || next.IsWord("INDEX") || next.IsWord("VIEW") || next.IsWord("UNIQUE")
            || next.IsWord("CLUSTERED") || next.IsWord("NONCLUSTERED") || next.IsWord("MATERIALIZED");
    }

    private static void Classify(Cursor cursor, ParsedMigration found, ISet<string> temporaryTables)
    {
        var line = cursor.Line;
        if (cursor.Accept("CREATE")) ReadCreate(cursor, found, line, temporaryTables);
        else if (cursor.Accept("DROP")) ReadDrop(cursor, found, line);
        else if (cursor.Accept("ALTER")) ReadAlterTable(cursor, found, line);
        else if (cursor.Accept("TRUNCATE")) ReadTruncate(cursor, found, line);
        else if (cursor.Accept("SET")) ReadSet(cursor, found);
        else ReadDataChange(cursor, found);
    }

    private static void ReadCreate(Cursor cursor, ParsedMigration found, int line, ISet<string> temporaryTables)
    {
        if (cursor.Accept("OR") && !cursor.Accept("REPLACE")) cursor.Accept("ALTER");
        cursor.Accept("GLOBAL");
        cursor.Accept("LOCAL");
        var isTemporary = cursor.Accept("TEMP") || cursor.Accept("TEMPORARY");
        cursor.Accept("UNLOGGED");
        cursor.Accept("MATERIALIZED");
        cursor.Accept("RECURSIVE");
        cursor.Accept("UNIQUE");
        var isClusteredExplicit = cursor.Accept("CLUSTERED") || cursor.Accept("NONCLUSTERED");

        if (cursor.Accept("TABLE"))
        {
            cursor.Accept("IF", "NOT", "EXISTS");
            var table = cursor.ReadName() ?? string.Empty;
            if (isTemporary)
            {
                temporaryTables.Add(ParsedMigration.NormalizeIdentifier(table));
                return;
            }

            // Partitions and LIKE copies take their keys from another table.
            var hasPrimaryKey = cursor.Contains("PRIMARY", "KEY") || cursor.Contains("PARTITION", "OF") || cursor.Contains("LIKE");
            found.CreateTables.Add(new CreateTableOp(table, hasPrimaryKey, line));
            found.RecordCreatedTable(table, line);
            found.RecordDdl(line);
            found.RecordKey(table, cursor.ReadColumnListAfter("PRIMARY", "KEY"));
        }
        else if (cursor.Accept("INDEX"))
        {
            var concurrently = cursor.Accept("CONCURRENTLY");
            var isPostgreSqlSyntax = cursor.Accept("IF", "NOT", "EXISTS") || concurrently;
            var index = cursor.Peek("ON") ? null : cursor.ReadName();
            cursor.Accept("ON");
            cursor.Accept("ONLY");
            var table = cursor.ReadName();
            if (cursor.Accept("USING"))
            {
                isPostgreSqlSyntax = true;
                cursor.ReadName();
            }
            var columns = cursor.ReadColumnList();
            foreach (var column in columns) found.RecordIndexedColumn(table, column);

            var online = cursor.Contains("ONLINE", "=", "ON");
            found.CreateIndexes.Add(new CreateIndexOp(index, table, columns, online, concurrently, isClusteredExplicit, line, IsPostgreSqlSyntax: isPostgreSqlSyntax));
            found.RecordDdl(line);
        }
        else if (cursor.Accept("VIEW"))
        {
            found.RecordDdl(line);
            if (cursor.SelectsStar()) found.SelectStars.Add(new SelectStarOp("CREATE VIEW", line));
        }
    }

    private static void ReadDrop(Cursor cursor, ParsedMigration found, int line)
    {
        if (cursor.Accept("TABLE"))
        {
            cursor.Accept("IF", "EXISTS");
            foreach (var table in cursor.ReadNameList())
                found.DropTables.Add(new DropTableOp(table, line));
            found.RecordDdl(line);
        }
        else if (cursor.Accept("INDEX"))
        {
            var concurrently = cursor.Accept("CONCURRENTLY");
            cursor.Accept("IF", "EXISTS");
            var index = cursor.ReadName();
            var table = cursor.Accept("ON") ? cursor.ReadName() : null;
            var online = concurrently || cursor.Contains("ONLINE", "=", "ON");
            found.DropIndexes.Add(new DropIndexOp(index, table, online, line));
            found.RecordDdl(line);
        }
    }

    private static void ReadTruncate(Cursor cursor, ParsedMigration found, int line)
    {
        cursor.Accept("TABLE");
        cursor.Accept("ONLY");
        foreach (var table in cursor.ReadNameList())
            found.TruncateTables.Add(new TruncateTableOp(table, line));
        found.RecordDdl(line);
    }

    private static void ReadSet(Cursor cursor, ParsedMigration found)
    {
        if (!cursor.Accept("LOCAL")) cursor.Accept("SESSION");
        if (cursor.Accept("LOCK_TIMEOUT")) found.HasLockTimeout = true;
    }

    private static void ReadAlterTable(Cursor cursor, ParsedMigration found, int line)
    {
        if (!cursor.Accept("TABLE")) return;
        cursor.Accept("IF", "EXISTS");
        cursor.Accept("ONLY");
        var table = cursor.ReadName() ?? string.Empty;
        var withNoCheck = cursor.Accept("WITH", "NOCHECK");
        cursor.Accept("WITH", "CHECK");
        found.RecordDdl(line);

        var previousWasAdd = false;
        foreach (var action in cursor.SplitByComma())
        {
            var actionLine = action.Line;

            // T-SQL lists several columns after one ADD. PostgreSQL repeats the verb.
            var isAdd = action.Accept("ADD") || (previousWasAdd && !action.PeekAny(AlterTableVerbs));
            previousWasAdd = isAdd;

            if (isAdd) ReadAdd(action, found, table, withNoCheck, actionLine);
            else if (action.Accept("DROP")) ReadDropColumn(action, found, table, actionLine);
            else if (action.Accept("ALTER")) ReadAlterColumn(action, found, table, actionLine);
            else if (action.Accept("RENAME") && !action.Peek("CONSTRAINT")) found.Renames.Add(new RenameOp("RENAME", table, actionLine));
        }
    }

    private static void ReadAdd(Cursor action, ParsedMigration found, string table, bool withNoCheck, int line)
    {
        if (action.Accept("CONSTRAINT")) action.ReadName();

        if (action.Peek("FOREIGN") || action.Peek("CHECK") || action.Peek("PRIMARY") || action.Peek("UNIQUE") || action.Peek("EXCLUDE") || action.Peek("DEFAULT"))
        {
            var isPrimaryKeyOrDefault = action.Peek("PRIMARY") || action.Peek("DEFAULT");
            var skipsValidation = withNoCheck || action.Contains("NOT", "VALID");
            found.AddConstraints.Add(new AddConstraintOp(table, skipsValidation, isPrimaryKeyOrDefault, line));
            if (action.Peek("PRIMARY") || action.Peek("UNIQUE"))
                found.RecordKey(table, action.ReadColumnListAfter(action.Peek("PRIMARY") ? ["PRIMARY", "KEY"] : ["UNIQUE"]));
            if (action.Accept("FOREIGN", "KEY"))
                found.AddForeignKeys.Add(new AddForeignKeyOp(table, action.ReadColumnList(), line));
            return;
        }

        action.Accept("COLUMN");
        action.Accept("IF", "NOT", "EXISTS");
        var column = action.ReadName();
        if (column is null) return;

        var hasDefault = action.Contains("DEFAULT") || action.Contains("GENERATED") || action.Contains("IDENTITY")
            || action.Peek("SERIAL") || action.Peek("BIGSERIAL") || action.Peek("SMALLSERIAL") || action.Peek("AS");
        var isUnboundedMax = action.Contains("VARCHAR", "(", "MAX") || action.Contains("NVARCHAR", "(", "MAX");
        found.AddColumns.Add(new AddColumnOp(table, column, action.Contains("NOT", "NULL"), hasDefault, isUnboundedMax, line));
    }

    private static void ReadDropColumn(Cursor action, ParsedMigration found, string table, int line)
    {
        if (action.Peek("CONSTRAINT")) return;
        action.Accept("COLUMN");
        action.Accept("IF", "EXISTS");
        found.DropColumns.Add(new DropColumnOp(table, action.ReadName(), line));
    }

    private static void ReadAlterColumn(Cursor action, ParsedMigration found, string table, int line)
    {
        action.Accept("COLUMN");
        var column = action.ReadName();

        // Changing or dropping a default, or dropping NOT NULL, only touches metadata.
        var isMetadataOnly = action.Peek("DROP") || action.Contains("SET", "DEFAULT") || action.Contains("SET", "STATISTICS");
        if (!isMetadataOnly) found.AlterColumns.Add(new AlterColumnOp(table, column, line));
    }

    private static void ReadDataChange(Cursor cursor, ParsedMigration found)
    {
        // Step over a leading "WITH name AS (...)" to reach the statement it belongs to.
        if (cursor.Peek("WITH")) cursor.SkipToAny("INSERT", "UPDATE", "DELETE", "SELECT");

        var line = cursor.Line;
        if (cursor.Accept("INSERT"))
        {
            if (cursor.SelectsStar()) found.SelectStars.Add(new SelectStarOp("INSERT ... SELECT", line));
            return;
        }

        string verb;
        if (cursor.Accept("UPDATE")) verb = "UPDATE";
        else if (cursor.Accept("DELETE")) verb = "DELETE";
        else return;

        var hasBatchLimit = cursor.Contains("TOP") || cursor.Contains("LIMIT");
        if (cursor.Accept("TOP")) cursor.SkipParentheses();
        cursor.Accept("FROM");
        cursor.Accept("ONLY");
        var table = cursor.ReadName();
        if (table is null || table.StartsWith("@", StringComparison.Ordinal)) return;

        found.Mutations.Add(new MutationOp(verb, table, cursor.ContainsAtTopLevel("WHERE"), hasBatchLimit, line));
    }

    private sealed class Cursor(List<SqlToken> tokens)
    {
        private int _position;

        private SqlToken? Current => _position < tokens.Count ? tokens[_position] : null;

        public int Line => (Current ?? tokens[tokens.Count - 1]).Line;

        public bool Peek(string word) => Current?.IsWord(word) == true;

        public bool PeekAny(HashSet<string> words) => Current is { Kind: SqlTokenKind.Word } token && words.Contains(token.Text);

        public bool Accept(params string[] words)
        {
            if (!MatchesAt(_position, words)) return false;
            _position += words.Length;
            return true;
        }

        public bool Contains(params string[] words)
        {
            for (var i = _position; i <= tokens.Count - words.Length; i++)
            {
                if (MatchesAt(i, words)) return true;
            }
            return false;
        }

        public bool ContainsAtTopLevel(string word) =>
            tokens.Skip(_position).Any(t => t.Depth == tokens[0].Depth && t.IsWord(word));

        public void SkipToAny(params string[] words)
        {
            while (Current is { } token && !(token.Depth == tokens[0].Depth && words.Any(token.IsWord)))
                _position++;
        }

        public void SkipParentheses()
        {
            if (Current?.IsSymbol('(') != true) return;
            var depth = Current.Depth;
            do _position++;
            while (Current is { } token && token.Depth > depth);
            _position++;
        }

        /// <summary>Reads "name" or "schema.name" and returns the last part.</summary>
        public string? ReadName()
        {
            if (Current?.IsName != true) return null;
            var name = tokens[_position++].Text;
            while (Current?.IsSymbol('.') == true && _position + 1 < tokens.Count && tokens[_position + 1].IsName)
            {
                name = tokens[_position + 1].Text;
                _position += 2;
            }
            return name;
        }

        public List<string> ReadNameList()
        {
            var names = new List<string>();
            while (ReadName() is { } name)
            {
                names.Add(name);
                if (Current?.IsSymbol(',') != true) break;
                _position++;
            }
            return names;
        }

        /// <summary>Reads "(a, b DESC)" as a, b. Returns nothing for expression indexes such as (lower(email)).</summary>
        public List<string> ReadColumnList()
        {
            var columns = new List<string>();
            if (Current?.IsSymbol('(') != true) return columns;

            var start = _position + 1;
            SkipParentheses();
            var expectName = true;
            for (var i = start; i < _position - 1; i++)
            {
                if (tokens[i].IsSymbol('(')) return new List<string>();
                if (expectName && tokens[i].IsName) columns.Add(tokens[i].Text);
                expectName = tokens[i].IsSymbol(',');
            }
            return columns;
        }

        /// <summary>Reads the column list that follows the given words, without moving the cursor.</summary>
        public List<string> ReadColumnListAfter(params string[] words)
        {
            for (var i = _position; i <= tokens.Count - words.Length; i++)
            {
                if (MatchesAt(i, words)) return new Cursor(tokens) { _position = i + words.Length }.ReadColumnList();
            }
            return new List<string>();
        }

        public IEnumerable<Cursor> SplitByComma()
        {
            var part = new List<SqlToken>();
            foreach (var token in tokens.Skip(_position))
            {
                if (token.IsSymbol(',') && token.Depth == tokens[0].Depth)
                {
                    if (part.Count > 0) yield return new Cursor(part);
                    part = new List<SqlToken>();
                }
                else
                {
                    part.Add(token);
                }
            }
            if (part.Count > 0) yield return new Cursor(part);
        }

        /// <summary>True for SELECT * or SELECT t.*, but not for COUNT(*), a * b, EXISTS (SELECT * ...) or IN (SELECT * ...).</summary>
        public bool SelectsStar()
        {
            for (var i = _position; i < tokens.Count; i++)
            {
                if (!tokens[i].IsWord("SELECT")) continue;
                if (i >= 2 && tokens[i - 1].IsSymbol('(') && (tokens[i - 2].IsWord("EXISTS") || tokens[i - 2].IsWord("IN"))) continue;

                for (var j = i + 1; j < tokens.Count && !(tokens[j].Depth == tokens[i].Depth && tokens[j].IsWord("FROM")); j++)
                {
                    if (!tokens[j].IsSymbol('*') || tokens[j].Depth != tokens[i].Depth) continue;
                    var before = tokens[j - 1];
                    if (before.IsWord("SELECT") || before.IsWord("DISTINCT") || before.IsWord("ALL") || before.IsSymbol(',') || before.IsSymbol('.'))
                        return true;
                }
            }
            return false;
        }

        private bool MatchesAt(int index, string[] words)
        {
            if (index + words.Length > tokens.Count) return false;
            for (var i = 0; i < words.Length; i++)
            {
                var token = tokens[index + i];
                var matches = token.Kind == SqlTokenKind.Symbol ? token.Text == words[i] : token.IsWord(words[i]);
                if (!matches) return false;
            }
            return true;
        }
    }
}
