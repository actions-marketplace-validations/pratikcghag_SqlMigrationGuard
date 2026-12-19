using System.Text.RegularExpressions;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using SqlMigrationGuard.Core.Models;
using SqlMigrationGuard.Core.Rules;

namespace SqlMigrationGuard.Core.Parsing;

/// <summary>
/// Parses T-SQL migration scripts using Microsoft's official TransactSql.ScriptDom AST parser,
/// with graceful PostgreSQL-aware fallback for syntax ScriptDom does not cover (e.g. CONCURRENTLY, RENAME COLUMN).
/// </summary>
public static class TSqlAstAnalyzer
{
    private static readonly Regex PgCreateIndexPattern = new(@"\bCREATE\s+(?:UNIQUE\s+)?INDEX\s+CONCURRENTLY\b(?<body>[^;]+);", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex PgRenamePattern = new(@"\bALTER\s+TABLE\s+[\w\.\[\]""]+\s+RENAME\s+(?:TO|COLUMN)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LockTimeoutPattern = new(@"\bSET\s+LOCK_TIMEOUT\b|\bSET\s+(?:LOCAL\s+)?lock_timeout\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static ParsedMigration Parse(string sql)
    {
        var parsed = new ParsedMigration { UsedAstParser = true };
        var parser = new TSql160Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(sql);
        var fragment = parser.Parse(reader, out var errors);

        if (fragment is not null)
        {
            var visitor = new MigrationScriptDomVisitor(parsed);
            fragment.Accept(visitor);
        }

        // Check SET LOCK_TIMEOUT (ScriptDom parses it as SetCommandStatement or GeneralSetCommand,
        // and PostgreSQL uses SET lock_timeout = '...').
        var stripped = RuleCatalog.StripCommentsPreservingOffsets(sql, MigrationFileKind.TSqlScript);
        if (LockTimeoutPattern.IsMatch(stripped))
        {
            parsed.HasLockTimeout = true;
        }

        // If ScriptDom encountered syntax errors (common for PostgreSQL-specific DDL like
        // CREATE INDEX CONCURRENTLY or ALTER TABLE ... RENAME COLUMN), supplement with PG-aware checks
        // without duplicating statements already captured by ScriptDom.
        if (errors.Count > 0)
        {
            SupplementNonTSqlStatements(parsed, sql, stripped);
        }

        return parsed;
    }

    private static void SupplementNonTSqlStatements(ParsedMigration parsed, string rawSql, string stripped)
    {
        foreach (Match m in PgCreateIndexPattern.Matches(stripped))
        {
            var line = RuleCatalog.GetLineNumber(rawSql, m.Index);
            if (!parsed.CreateIndexes.Any(i => i.LineNumber == line))
            {
                parsed.CreateIndexes.Add(new CreateIndexOp(null, null, [], HasOnlineOn: false, HasConcurrently: true, IsClusteredOrNonClusteredExplicit: false, line));
                parsed.RecordDdl(line);
            }
        }

        foreach (Match m in PgRenamePattern.Matches(stripped))
        {
            var line = RuleCatalog.GetLineNumber(rawSql, m.Index);
            if (!parsed.Renames.Any(r => r.LineNumber == line))
            {
                parsed.Renames.Add(new RenameOp("RENAME", null, line));
                parsed.RecordDdl(line);
            }
        }

        // PostgreSQL CREATE [UNIQUE] INDEX without CONCURRENTLY that failed ScriptDom (e.g. USING gin/btree or IF NOT EXISTS)
        var pgStdIdx = Regex.Matches(stripped, @"\bCREATE\s+(?:UNIQUE\s+)?INDEX\b(?<body>[^;]+);", RegexOptions.IgnoreCase);
        foreach (Match m in pgStdIdx)
        {
            var line = RuleCatalog.GetLineNumber(rawSql, m.Index);
            if (parsed.CreateIndexes.Any(i => i.LineNumber == line)) continue;
            var body = m.Groups["body"].Value;
            var hasConcurrent = Regex.IsMatch(body, @"\bCONCURRENTLY\b", RegexOptions.IgnoreCase);
            var hasOnline = Regex.IsMatch(body, @"\bONLINE\s*=\s*ON\b", RegexOptions.IgnoreCase);
            var isClustered = Regex.IsMatch(body, @"\bNONCLUSTERED\b|\bCLUSTERED\b", RegexOptions.IgnoreCase);
            parsed.CreateIndexes.Add(new CreateIndexOp(null, null, [], hasOnline, hasConcurrent, isClustered, line));
            parsed.RecordDdl(line);
        }

        // PostgreSQL DROP INDEX without CONCURRENTLY
        var pgDropIdx = Regex.Matches(stripped, @"\bDROP\s+INDEX\b(?<body>[^;]+);", RegexOptions.IgnoreCase);
        foreach (Match m in pgDropIdx)
        {
            var line = RuleCatalog.GetLineNumber(rawSql, m.Index);
            if (parsed.DropIndexes.Any(i => i.LineNumber == line)) continue;
            var body = m.Groups["body"].Value;
            var isOnline = Regex.IsMatch(body, @"\bCONCURRENTLY\b|\bONLINE\s*=\s*ON\b", RegexOptions.IgnoreCase);
            parsed.DropIndexes.Add(new DropIndexOp(null, null, isOnline, line));
            parsed.RecordDdl(line);
        }

        var ddlMatches = Regex.Matches(stripped, @"\b(ALTER\s+TABLE|CREATE\s+TABLE|DROP\s+TABLE|CREATE\s+(?:UNIQUE\s+)?(?:NONCLUSTERED\s+)?INDEX)\b", RegexOptions.IgnoreCase);
        if (ddlMatches.Count > parsed.DdlStatementCount)
        {
            parsed.DdlStatementCount = ddlMatches.Count;
        }
    }

    private sealed class MigrationScriptDomVisitor(ParsedMigration target) : TSqlFragmentVisitor
    {
        public override void Visit(CreateTableStatement node)
        {
            var tableName = node.SchemaObjectName?.BaseIdentifier?.Value;
            target.RecordCreatedTable(tableName, node.StartLine);
            target.RecordDdl(node.StartLine);

            var hasPk = false;
            if (node.Definition?.TableConstraints is not null)
            {
                hasPk = node.Definition.TableConstraints.OfType<UniqueConstraintDefinition>().Any(c => c.IsPrimaryKey);
            }

            if (node.Definition?.ColumnDefinitions is not null)
            {
                foreach (var col in node.Definition.ColumnDefinitions)
                {
                    if (col.Constraints.OfType<UniqueConstraintDefinition>().Any(c => c.IsPrimaryKey))
                        hasPk = true;

                    if (IsUnboundedMaxType(col.DataType))
                    {
                        target.AddColumns.Add(new AddColumnOp(
                            tableName ?? string.Empty,
                            col.ColumnIdentifier?.Value ?? string.Empty,
                            IsNotNull: false,
                            HasDefaultOrIdentity: true,
                            IsUnboundedMax: true,
                            col.StartLine));
                    }
                }
            }

            target.CreateTables.Add(new CreateTableOp(tableName ?? string.Empty, hasPk, node.StartLine));
            base.Visit(node);
        }

        public override void Visit(DropTableStatement node)
        {
            target.RecordDdl(node.StartLine);
            foreach (var obj in node.Objects)
            {
                target.DropTables.Add(new DropTableOp(obj.BaseIdentifier?.Value ?? string.Empty, node.StartLine));
            }
            base.Visit(node);
        }

        public override void Visit(TruncateTableStatement node)
        {
            target.RecordDdl(node.StartLine);
            target.TruncateTables.Add(new TruncateTableOp(node.TableName?.BaseIdentifier?.Value ?? string.Empty, node.StartLine));
            base.Visit(node);
        }

        public override void Visit(AlterTableDropTableElementStatement node)
        {
            target.RecordDdl(node.StartLine);
            var tableName = node.SchemaObjectName?.BaseIdentifier?.Value;
            foreach (var elem in node.AlterTableDropTableElements)
            {
                if (elem.TableElementType == TableElementType.Column)
                {
                    target.DropColumns.Add(new DropColumnOp(tableName, elem.Name?.Value, elem.StartLine));
                }
            }
            base.Visit(node);
        }

        public override void Visit(AlterTableAddTableElementStatement node)
        {
            target.RecordDdl(node.StartLine);
            var tableName = node.SchemaObjectName?.BaseIdentifier?.Value ?? string.Empty;

            if (node.Definition?.ColumnDefinitions is not null)
            {
                foreach (var col in node.Definition.ColumnDefinitions)
                {
                    var isNotNull = col.Constraints.OfType<NullableConstraintDefinition>().Any(c => !c.Nullable);
                    var hasDefault = col.DefaultConstraint is not null
                        || col.IdentityOptions is not null
                        || col.ComputedColumnExpression is not null
                        || col.Constraints.OfType<DefaultConstraintDefinition>().Any();
                    var isMax = IsUnboundedMaxType(col.DataType);

                    target.AddColumns.Add(new AddColumnOp(
                        tableName,
                        col.ColumnIdentifier?.Value ?? string.Empty,
                        isNotNull,
                        hasDefault,
                        isMax,
                        col.StartLine));
                }
            }

            if (node.Definition?.TableConstraints is not null)
            {
                var isWithNoCheck = node.ExistingRowsCheckEnforcement == ConstraintEnforcement.NoCheck;
                foreach (var constraint in node.Definition.TableConstraints)
                {
                    var isPkOrDefault = constraint is UniqueConstraintDefinition { IsPrimaryKey: true } or DefaultConstraintDefinition;
                    target.AddConstraints.Add(new AddConstraintOp(tableName, isWithNoCheck, isPkOrDefault, constraint.StartLine));

                    if (constraint is ForeignKeyConstraintDefinition fk)
                    {
                        var cols = fk.Columns.Select(c => c.Value).ToList();
                        target.AddForeignKeys.Add(new AddForeignKeyOp(tableName, cols, fk.StartLine));
                    }
                }
            }

            base.Visit(node);
        }

        public override void Visit(AlterTableAlterColumnStatement node)
        {
            target.RecordDdl(node.StartLine);
            target.AlterColumns.Add(new AlterColumnOp(
                node.SchemaObjectName?.BaseIdentifier?.Value,
                node.ColumnIdentifier?.Value,
                node.StartLine));
            base.Visit(node);
        }

        public override void Visit(CreateIndexStatement node)
        {
            target.RecordDdl(node.StartLine);
            var tableName = node.OnName?.BaseIdentifier?.Value;
            var cols = node.Columns
                .Select(c => c.Column?.MultiPartIdentifier?.Identifiers?.LastOrDefault()?.Value)
                .Where(c => !string.IsNullOrEmpty(c))
                .Cast<string>()
                .ToList();

            foreach (var col in cols)
                target.RecordIndexedColumn(tableName, col);

            var hasOnline = node.IndexOptions.OfType<OnlineIndexOption>().Any(o => o.OptionState == OptionState.On);
            var isClusteredExplicit = node.Clustered.HasValue;

            target.CreateIndexes.Add(new CreateIndexOp(
                node.Name?.Value,
                tableName,
                cols,
                HasOnlineOn: hasOnline,
                HasConcurrently: false,
                IsClusteredOrNonClusteredExplicit: isClusteredExplicit,
                node.StartLine));

            base.Visit(node);
        }

        public override void Visit(DropIndexStatement node)
        {
            target.RecordDdl(node.StartLine);
            foreach (var clause in node.DropIndexClauses)
            {
                if (clause is DropIndexClause dropClause)
                {
                    var hasOnline = dropClause.Options.OfType<OnlineIndexOption>().Any(o => o.OptionState == OptionState.On);
                    target.DropIndexes.Add(new DropIndexOp(
                        dropClause.Index?.Value,
                        dropClause.Object?.BaseIdentifier?.Value,
                        hasOnline,
                        dropClause.StartLine));
                }
            }
            base.Visit(node);
        }

        public override void Visit(UpdateStatement node)
        {
            var spec = node.UpdateSpecification;
            var hasWhere = spec?.WhereClause is not null;
            var hasTop = spec?.TopRowFilter is not null;
            var tableName = (spec?.Target as NamedTableReference)?.SchemaObject?.BaseIdentifier?.Value;
            target.Mutations.Add(new MutationOp("UPDATE", tableName, hasWhere, hasTop, node.StartLine));
            base.Visit(node);
        }

        public override void Visit(DeleteStatement node)
        {
            var spec = node.DeleteSpecification;
            var hasWhere = spec?.WhereClause is not null;
            var hasTop = spec?.TopRowFilter is not null;
            var tableName = (spec?.Target as NamedTableReference)?.SchemaObject?.BaseIdentifier?.Value;
            target.Mutations.Add(new MutationOp("DELETE", tableName, hasWhere, hasTop, node.StartLine));
            base.Visit(node);
        }

        public override void Visit(ExecuteStatement node)
        {
            var spec = node.ExecuteSpecification?.ExecutableEntity;
            if (spec is ExecutableStringList)
            {
                target.DynamicSqlCalls.Add(new DynamicSqlOp("EXEC(...)", node.StartLine));
            }
            else if (spec is ExecutableProcedureReference proc)
            {
                var procName = proc.ProcedureReference?.ProcedureReference?.Name?.BaseIdentifier?.Value;
                if (string.Equals(procName, "sp_executesql", StringComparison.OrdinalIgnoreCase))
                {
                    target.DynamicSqlCalls.Add(new DynamicSqlOp("sp_executesql", node.StartLine));
                }
                else if (string.Equals(procName, "sp_rename", StringComparison.OrdinalIgnoreCase))
                {
                    target.Renames.Add(new RenameOp("sp_rename", null, node.StartLine));
                    target.RecordDdl(node.StartLine);
                }
            }
            base.Visit(node);
        }

        public override void Visit(BeginTransactionStatement node)
        {
            target.HasBeginTransaction = true;
            base.Visit(node);
        }

        public override void Visit(PredicateSetStatement node)
        {
            if (node.Options.HasFlag(SetOptions.XactAbort) && node.IsOn)
            {
                target.HasXactAbortOn = true;
            }
            base.Visit(node);
        }

        public override void Visit(GeneralSetCommand node)
        {
            if (node.CommandType == GeneralSetCommandType.LockTimeout)
            {
                target.HasLockTimeout = true;
            }
            base.Visit(node);
        }

        public override void Visit(CreateViewStatement node)
        {
            target.RecordDdl(node.StartLine);
            if (ContainsSelectStar(node.SelectStatement))
            {
                target.SelectStars.Add(new SelectStarOp("CREATE VIEW", node.StartLine));
            }
            base.Visit(node);
        }

        public override void Visit(InsertStatement node)
        {
            if (node.InsertSpecification?.InsertSource is SelectInsertSource selectSource
                && ContainsSelectStar(selectSource.Select))
            {
                target.SelectStars.Add(new SelectStarOp("INSERT ... SELECT", node.StartLine));
            }
            base.Visit(node);
        }

        private static bool ContainsSelectStar(TSqlFragment? fragment)
        {
            if (fragment is null) return false;
            var detector = new SelectStarDetector();
            fragment.Accept(detector);
            return detector.Found;
        }

        private static bool IsUnboundedMaxType(DataTypeReference? dataType)
        {
            if (dataType is not SqlDataTypeReference sqlType) return false;
            var isVarString = sqlType.SqlDataTypeOption is SqlDataTypeOption.NVarChar or SqlDataTypeOption.VarChar;
            if (!isVarString || sqlType.Parameters.Count == 0) return false;
            return sqlType.Parameters[0] is MaxLiteral;
        }

        private sealed class SelectStarDetector : TSqlFragmentVisitor
        {
            public bool Found { get; private set; }
            public override void Visit(SelectStarExpression node)
            {
                Found = true;
            }
        }
    }
}
