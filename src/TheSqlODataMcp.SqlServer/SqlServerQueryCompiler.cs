using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Json;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.SqlServer;

public sealed class SqlServerCompilationException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

public sealed record SqlServerParameter(string Name, SqlDbType Type, object? Value, int Size = -1, byte Precision = 0, byte Scale = 0);

public sealed class CompiledQuery
{
    internal CompiledQuery(string sql, IReadOnlyList<SqlServerParameter> parameters, string? countSql)
    {
        Sql = sql;
        Parameters = parameters;
        CountSql = countSql;
    }

    public string Sql { get; }

    public IReadOnlyList<SqlServerParameter> Parameters { get; }

    /// <summary>An optional separate controlled count query; null when the caller did not request it.</summary>
    public string? CountSql { get; }
}

/// <summary>
/// Compiles a <see cref="CqmPlan"/> into exactly one parameterized SQL Server <c>SELECT</c>. Identifiers come
/// only from the bound catalog; every literal becomes a typed parameter. Count is a separate controlled query.
/// </summary>
public sealed class SqlServerQueryCompiler
{
    /// <summary>Upper bound for one compiled expression. Caps any construct that repeats its operands.</summary>
    internal const int MaxSqlLength = 65_536;

    /// <summary>Upper bound for the whole statement, checked while it is assembled (not after).</summary>
    internal const int MaxStatementLength = 1_048_576;

    /// <summary>SQL Server allows 2,100 RPC parameters; stay below it so validation and execution agree.</summary>
    internal const int MaxParameters = 2_000;

    /// <summary>Longest literal pattern for contains/startsWith/endsWith; escaped LIKE patterns above ~4,000 characters fail on SQL Server.</summary>
    internal const int MaxTextPatternLength = 1_900;

    public static CompiledQuery Compile(CqmPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var context = new CompileContext(plan);
        var sql = BuildSelect(context, forCount: false);
        var countSql = plan.Query.IncludeTotalCount ? BuildCount(context) : null;
        return new CompiledQuery(sql, context.Parameters, countSql);
    }

    private static string BuildSelect(CompileContext context, bool forCount)
    {
        var query = context.Plan.Query;
        var builder = new StringBuilder();
        builder.Append("SELECT ");
        if (query.Distinct)
        {
            builder.Append("DISTINCT ");
        }

        var firstColumn = true;
        foreach (var column in context.Plan.Columns)
        {
            if (!firstColumn)
            {
                builder.Append(", ");
            }

            firstColumn = false;
            builder.Append(context.Expression(column.Expression)).Append(" AS ").Append(Quote(column.Alias));
            EnforceStatementBudget(builder);
        }

        builder.Append(" FROM ").Append(CompileContext.Source(query.From));
        for (var index = 0; index < query.Joins.Count; index++)
        {
            var join = query.Joins[index];
            var source = context.Plan.Bound.Sources[index + 1];
            builder.Append(join.Type == CqmJoinType.Inner ? " INNER JOIN " : " LEFT JOIN ");
            builder.Append(CompileContext.Source(join.Source)).Append(" ON ");
            if (join.On is not null)
            {
                builder.Append(context.Expression(join.On));
            }
            else
            {
                builder.Append(context.RelationshipCondition(index, source));
            }

            EnforceStatementBudget(builder);
        }

        if (query.Where is not null)
        {
            builder.Append(" WHERE ").Append(context.Expression(query.Where));
            EnforceStatementBudget(builder);
        }

        if (query.GroupBy.Count > 0)
        {
            builder.Append(" GROUP BY ");
            for (var index = 0; index < query.GroupBy.Count; index++)
            {
                builder.Append(index == 0 ? string.Empty : ", ").Append(context.Expression(query.GroupBy[index]));
                EnforceStatementBudget(builder);
            }
        }

        if (query.Having is not null)
        {
            builder.Append(" HAVING ").Append(context.Expression(query.Having));
            EnforceStatementBudget(builder);
        }

        if (!forCount)
        {
            builder.Append(context.OrderByClause());
            EnforceStatementBudget(builder);
            if (query.Page.Offset > 0 || query.Page.Limit > 0)
            {
                var offset = context.AddParameter(query.Page.Offset, SqlDbType.Int);
                var limit = context.AddParameter(query.Page.Limit, SqlDbType.Int);
                builder.Append(" OFFSET ").Append(offset).Append(" ROWS FETCH NEXT ").Append(limit).Append(" ROWS ONLY");
            }
        }

        return builder.ToString();
    }

    private static void EnforceStatementBudget(StringBuilder builder)
    {
        if (builder.Length > MaxStatementLength)
        {
            throw new SqlServerCompilationException(
                CqmValidationErrorCodes.LimitExceeded,
                "The compiled query exceeds the maximum SQL size; simplify or flatten the query.");
        }
    }

    private static string BuildCount(CompileContext context)
    {
        var inner = BuildSelect(context, forCount: true);
        return $"SELECT COUNT_BIG(*) FROM ({inner}) AS {Quote("countSource")}";
    }

    private sealed class CompileContext(CqmPlan plan)
    {
        private readonly List<SqlServerParameter> parameters = [];
        private readonly Dictionary<string, string> parameterNames = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> aliasExpansions = new(StringComparer.Ordinal);

        public CqmPlan Plan { get; } = plan;

        public IReadOnlyList<SqlServerParameter> Parameters => parameters;

        public static string Source(CqmEntitySource source)
        {
            var separator = source.Entity.IndexOf('.', StringComparison.Ordinal);
            var schema = source.Entity[..separator];
            var objectName = source.Entity[(separator + 1)..];
            return $"{Quote(schema)}.{Quote(objectName)} AS {Quote(source.Alias)}";
        }

        public string Expression(CqmExpression expression)
        {
            var sql = ExpressionCore(expression);
            if (sql.Length > MaxSqlLength)
            {
                throw new SqlServerCompilationException(
                    CqmValidationErrorCodes.LimitExceeded,
                    "The compiled expression exceeds the maximum SQL size; simplify or flatten the query.");
            }

            return sql;
        }

        private string ExpressionCore(CqmExpression expression) => expression switch
        {
            CqmFieldExpression field => Field(field),
            CqmLiteralExpression literal => AddLiteral(literal),
            CqmAliasExpression alias => AliasExpression(alias),
            CqmOperatorExpression op => Operator(op),
            CqmFunctionExpression function => Function(function),
            CqmAggregateExpression aggregate => Aggregate(aggregate),
            _ => throw new SqlServerCompilationException("compile.expressionUnsupported", "The expression form is not supported."),
        };

        /// <summary>
        /// Compiles the arguments of one node and refuses to continue as soon as their combined text could not fit
        /// the per-expression bound, so an oversized node is rejected before its text is joined or interpolated.
        /// </summary>
        private string[] CompileArguments(IReadOnlyList<CqmExpression> expressions)
        {
            var compiled = new string[expressions.Count];
            long total = 0;
            for (var index = 0; index < compiled.Length; index++)
            {
                compiled[index] = Expression(expressions[index]);
                total += compiled[index].Length;
                if (total > MaxSqlLength)
                {
                    throw new SqlServerCompilationException(
                        CqmValidationErrorCodes.LimitExceeded,
                        "The compiled expression exceeds the maximum SQL size; simplify or flatten the query.");
                }
            }

            return compiled;
        }

        private string AliasExpression(CqmAliasExpression alias)
        {
            // A select item is compiled once per statement: every later reference reuses the same SQL text, so a
            // request cannot multiply compile cost (or literal copies) by the number of alias references (Q4c-01).
            if (aliasExpansions.TryGetValue(alias.Alias, out var cached))
            {
                return cached;
            }

            var item = Plan.Query.Select.FirstOrDefault(candidate => string.Equals(candidate.Alias, alias.Alias, StringComparison.Ordinal))
                ?? throw new SqlServerCompilationException("compile.aliasNotFound", $"The alias '{alias.Alias}' does not name a select output.");
            var sql = Expression(item.Expression);
            aliasExpansions[alias.Alias] = sql;
            return sql;
        }

        private static string Field(CqmFieldExpression field)
        {
            var separator = field.Field.IndexOf('.', StringComparison.Ordinal);
            var alias = field.Field[..separator];
            var name = field.Field[(separator + 1)..];
            return $"{Quote(alias)}.{Quote(name)}";
        }

        private string Operator(CqmOperatorExpression op)
        {
            if (op.Operator is CqmOperator.Contains or CqmOperator.StartsWith or CqmOperator.EndsWith
                && op.Arguments.Count == 2
                && op.Arguments[1] is CqmLiteralExpression { Value.ValueKind: JsonValueKind.String } pattern
                && pattern.Value.GetString()!.Length > MaxTextPatternLength)
            {
                throw new SqlServerCompilationException(
                    CqmValidationErrorCodes.LimitExceeded,
                    $"A text-matching pattern is longer than {MaxTextPatternLength:N0} characters.");
            }

            var arguments = CompileArguments(op.Arguments);
            return op.Operator switch
            {
                CqmOperator.And => $"({string.Join(" AND ", arguments)})",
                CqmOperator.Or => $"({string.Join(" OR ", arguments)})",
                CqmOperator.Not => $"(NOT {arguments[0]})",
                CqmOperator.Eq => $"({arguments[0]} = {arguments[1]})",
                CqmOperator.Ne => $"({arguments[0]} <> {arguments[1]})",
                CqmOperator.Gt => $"({arguments[0]} > {arguments[1]})",
                CqmOperator.Ge => $"({arguments[0]} >= {arguments[1]})",
                CqmOperator.Lt => $"({arguments[0]} < {arguments[1]})",
                CqmOperator.Le => $"({arguments[0]} <= {arguments[1]})",
                CqmOperator.In => $"({arguments[0]} IN ({string.Join(", ", arguments.Skip(1))}))",
                CqmOperator.NotIn => $"({arguments[0]} NOT IN ({string.Join(", ", arguments.Skip(1))}))",
                CqmOperator.Between => $"({arguments[0]} BETWEEN {arguments[1]} AND {arguments[2]})",
                CqmOperator.IsNull => $"({arguments[0]} IS NULL)",
                CqmOperator.IsNotNull => $"({arguments[0]} IS NOT NULL)",
                CqmOperator.Contains => $"({arguments[0]} LIKE N'%' + {EscapeLikePattern(arguments[1])} + N'%' ESCAPE N'\\')",
                CqmOperator.StartsWith => $"({arguments[0]} LIKE {EscapeLikePattern(arguments[1])} + N'%' ESCAPE N'\\')",
                CqmOperator.EndsWith => $"({arguments[0]} LIKE N'%' + {EscapeLikePattern(arguments[1])} ESCAPE N'\\')",
                CqmOperator.Add => $"({arguments[0]} + {arguments[1]})",
                CqmOperator.Subtract => $"({arguments[0]} - {arguments[1]})",
                CqmOperator.Multiply => $"({arguments[0]} * {arguments[1]})",
                CqmOperator.Divide => $"({arguments[0]} / {arguments[1]})",
                CqmOperator.Modulo => $"({arguments[0]} % {arguments[1]})",
                CqmOperator.Negate => $"(-{arguments[0]})",
                _ => throw new SqlServerCompilationException("compile.operatorUnsupported", $"The operator '{op.Operator}' is not supported."),
            };
        }

        private string Function(CqmFunctionExpression function)
        {
            // The dateTrunc unit is structure, not data: it is validated against a fixed vocabulary and never
            // becomes a parameter.
            var arguments = function.Function == CqmFunction.DateTrunc
                ? [string.Empty, Expression(function.Arguments[1])]
                : CompileArguments(function.Arguments);
            return function.Function switch
            {
                CqmFunction.Lower => $"LOWER({arguments[0]})",
                CqmFunction.Upper => $"UPPER({arguments[0]})",
                CqmFunction.Trim => $"TRIM({arguments[0]})",
                CqmFunction.Length => $"LEN({arguments[0]})",
                CqmFunction.Concat => $"CONCAT({string.Join(", ", arguments)})",
                CqmFunction.Substring => $"SUBSTRING({arguments[0]}, {arguments[1]}, {arguments[2]})",
                CqmFunction.Year => $"YEAR({arguments[0]})",
                CqmFunction.Month => $"MONTH({arguments[0]})",
                CqmFunction.Day => $"DAY({arguments[0]})",
                CqmFunction.DateTrunc => DateTrunc(DateTruncUnit(function.Arguments[0]), arguments[1]),
                CqmFunction.Round => arguments.Length == 2 ? $"ROUND({arguments[0]}, {arguments[1]})" : $"ROUND({arguments[0]}, 0)",
                CqmFunction.Floor => $"FLOOR({arguments[0]})",
                CqmFunction.Ceiling => $"CEILING({arguments[0]})",
                CqmFunction.Absolute => $"ABS({arguments[0]})",
                CqmFunction.Coalesce => $"COALESCE({string.Join(", ", arguments)})",
                _ => throw new SqlServerCompilationException("compile.functionUnsupported", $"The function '{function.Function}' is not supported."),
            };
        }

        private string Aggregate(CqmAggregateExpression aggregate)
        {
            if (aggregate.Aggregate == CqmAggregate.Count && aggregate.Expression is null)
            {
                return "COUNT_BIG(*)";
            }

            var argument = Expression(aggregate.Expression!);
            var distinct = aggregate.Distinct ? "DISTINCT " : string.Empty;
            return aggregate.Aggregate switch
            {
                CqmAggregate.Count => $"COUNT_BIG({distinct}{argument})",
                CqmAggregate.Sum => IsIntegerExpression(aggregate.Expression!)
                    ? $"SUM({distinct}CAST({argument} AS bigint))"
                    : $"SUM({distinct}{argument})",
                CqmAggregate.Average => IsIntegerExpression(aggregate.Expression!)
                    ? $"AVG({distinct}CAST({argument} AS decimal(38, 19)))"
                    : $"AVG({distinct}{argument})",
                CqmAggregate.Minimum => $"MIN({argument})",
                CqmAggregate.Maximum => $"MAX({argument})",
                _ => throw new SqlServerCompilationException("compile.aggregateUnsupported", $"The aggregate '{aggregate.Aggregate}' is not supported."),
            };
        }

        private bool IsIntegerExpression(CqmExpression expression) => expression switch
        {
            CqmFieldExpression field => FieldType(field) is CanonicalScalarType.Int16 or CanonicalScalarType.Int32 or CanonicalScalarType.Int64,
            CqmLiteralExpression { Type: CanonicalScalarType.Int16 or CanonicalScalarType.Int32 or CanonicalScalarType.Int64 } => true,
            CqmLiteralExpression { Type: null, Value.ValueKind: System.Text.Json.JsonValueKind.Number } literal
                when literal.Value.TryGetInt64(out _) => true,
            CqmOperatorExpression { Operator: CqmOperator.Add or CqmOperator.Subtract or CqmOperator.Multiply or CqmOperator.Divide or CqmOperator.Modulo or CqmOperator.Negate } op =>
                op.Arguments.All(IsIntegerExpression),
            _ => false,
        };

        private CanonicalScalarType? FieldType(CqmFieldExpression field)
        {
            var separator = field.Field.IndexOf('.', StringComparison.Ordinal);
            var entity = Plan.Bound.FindEntity(field.Field[..separator]);
            return entity?.Fields
                .FirstOrDefault(candidate => string.Equals(candidate.Physical.Name, field.Field[(separator + 1)..], StringComparison.Ordinal))
                ?.Physical.CanonicalType;
        }

        /// <summary>
        /// Escapes the LIKE metacharacters of a pattern expression with <c>\</c> so caller text can only match
        /// itself (LIKE keeps trailing spaces significant, unlike <c>=</c> and <c>LEN</c>).
        /// </summary>
        private static string EscapeLikePattern(string pattern) =>
            $"REPLACE(REPLACE(REPLACE(REPLACE(CAST({pattern} AS nvarchar(max)), N'\\', N'\\\\'), N'%', N'\\%'), N'_', N'\\_'), N'[', N'\\[')";

        /// <summary>
        /// Deterministic truncation: anchored on Monday 0001-01-01 (so every <c>datetime2</c> value has a
        /// non-negative day count, weeks start on Monday independently of <c>@@DATEFIRST</c>) and always
        /// returning <c>datetime2</c>. Units up to <c>hour</c> reference the argument once, so nested calls
        /// cannot multiply the SQL text; <c>minute</c>/<c>second</c> anchor on the value's own date to avoid
        /// <c>DATEDIFF</c> int overflow and reference it three times (bounded by <see cref="MaxSqlLength"/>).
        /// </summary>
        private static string DateTrunc(string unit, string argument)
        {
            const string anchor = "CAST(N'00010101' AS datetime2)";
            var value = $"CAST({argument} AS datetime2)";
            switch (unit)
            {
                case "year" or "quarter" or "month" or "day" or "hour":
                    return $"DATEADD({unit}, DATEDIFF({unit}, {anchor}, {value}), {anchor})";
                case "week":
                    return $"DATEADD(day, (DATEDIFF(day, {anchor}, {value}) / 7) * 7, {anchor})";
                default:
                    var day = $"CAST(CAST({argument} AS date) AS datetime2)";
                    return $"DATEADD({unit}, DATEDIFF({unit}, {day}, {value}), {day})";
            }
        }

        private static string DateTruncUnit(CqmExpression expression)
        {
            if (expression is not CqmLiteralExpression { Value.ValueKind: JsonValueKind.String } literal)
            {
                throw new SqlServerCompilationException("compile.dateTruncUnit", "dateTrunc requires a literal unit.");
            }

            var unit = literal.Value.GetString()!.ToLowerInvariant();
            return unit switch
            {
                "year" => "year",
                "quarter" => "quarter",
                "month" => "month",
                "week" => "week",
                "day" => "day",
                "hour" => "hour",
                "minute" => "minute",
                "second" => "second",
                _ => throw new SqlServerCompilationException("compile.dateTruncUnit", $"The dateTrunc unit '{unit}' is not supported."),
            };
        }

        public string RelationshipCondition(int joinIndex, BoundSource joined)
        {
            var relationshipName = joined.RelationshipName
                ?? throw new SqlServerCompilationException("compile.relationshipMissing", "The join has no resolved relationship.");
            for (var index = 0; index <= joinIndex; index++)
            {
                var source = Plan.Bound.Sources[index];
                var relationship = source.Entity.Relationships.FirstOrDefault(candidate =>
                    string.Equals(candidate.Name, relationshipName, StringComparison.Ordinal)
                    && candidate.Target.Equals(joined.Entity.Physical.Identity));
                if (relationship is null)
                {
                    continue;
                }

                return string.Join(" AND ", relationship.FieldPairs.Select(pair =>
                    $"({Quote(source.Alias)}.{Quote(pair.SourceField)} = {Quote(joined.Alias)}.{Quote(pair.TargetField)})"));
            }

            throw new SqlServerCompilationException("compile.relationshipMissing", "The resolved relationship is not present on an earlier source.");
        }

        public string OrderByClause()
        {
            var query = Plan.Query;
            if (query.OrderBy.Count > 0)
            {
                return " ORDER BY " + string.Join(", ", query.OrderBy.Select(item =>
                    $"{Expression(item.Expression)} {(item.Direction == CqmSortDirection.Desc ? "DESC" : "ASC")}"));
            }

            if (Plan.IsAnalytical || query.Distinct)
            {
                if (query.Page.Offset > 0)
                {
                    throw new SqlServerCompilationException(
                        "cqm.orderRequired",
                        "A nonzero offset requires an explicit ordering for analytical or distinct queries.");
                }

                // SQL Server 145: a DISTINCT query may only order by items in its select list, and
                // ORDER BY (SELECT NULL) is not one of them. Ordinal 1 is always in the select list.
                return query.Distinct ? " ORDER BY 1 ASC" : " ORDER BY (SELECT NULL)";
            }

            var root = Plan.Bound.FindEntity(query.From.Alias);
            var keyFields = root?.EffectiveKeyFields ?? [];
            if (keyFields.Count > 0)
            {
                return " ORDER BY " + string.Join(", ", keyFields.Select(field => $"{Quote(query.From.Alias)}.{Quote(field)} ASC"));
            }

            if (query.Page.Offset > 0)
            {
                throw new SqlServerCompilationException("cqm.orderRequired", "A nonzero offset requires an explicit ordering on a keyless source.");
            }

            return " ORDER BY (SELECT NULL)";
        }

        private string AddLiteral(CqmLiteralExpression literal)
        {
            (SqlDbType Type, object? Value) converted;
            try
            {
                converted = Literal(literal);
            }
            catch (Exception ex) when (ex is FormatException or InvalidOperationException or OverflowException or InvalidCastException or ArgumentException)
            {
                // Only the typed-parameter conversion is a caller error; any other exception is a gateway bug.
                throw new SqlServerCompilationException(CqmValidationErrorCodes.LiteralTypeInvalid, "A literal value cannot be represented as a typed SQL parameter.");
            }

            return AddParameter(converted.Value, converted.Type);
        }

        /// <summary>
        /// Registers a typed parameter. Equal (type, value) pairs share one name so an expression that appears in
        /// SELECT, GROUP BY, HAVING and ORDER BY compiles to identical text, which SQL Server requires to
        /// recognise a grouped expression (error 8120 otherwise).
        /// </summary>
        public string AddParameter(object? value, SqlDbType type)
        {
            var key = string.Create(CultureInfo.InvariantCulture, $"{(int)type}|{ValueKey(value)}");
            if (parameterNames.TryGetValue(key, out var existing))
            {
                return existing;
            }

            if (parameters.Count >= MaxParameters)
            {
                throw new SqlServerCompilationException(
                    CqmValidationErrorCodes.LimitExceeded,
                    $"The query needs more than {MaxParameters:N0} distinct parameters; reduce the number of distinct literal values.");
            }

            var name = $"@p{parameters.Count.ToString(CultureInfo.InvariantCulture)}";
            parameters.Add(new SqlServerParameter(name, type, value));
            parameterNames[key] = name;
            return name;
        }

        private static string ValueKey(object? value) => value switch
        {
            null or DBNull => "null",
            string text => "s:" + text,
            byte[] bytes => "b:" + Convert.ToBase64String(bytes),
            DateTime dateTime => "dt:" + dateTime.ToString("O", CultureInfo.InvariantCulture),
            DateTimeOffset offset => "dto:" + offset.ToString("O", CultureInfo.InvariantCulture),
            TimeSpan time => "t:" + time.ToString("c", CultureInfo.InvariantCulture),
            double number => "d:" + number.ToString("R", CultureInfo.InvariantCulture),
            IFormattable formattable => value.GetType().Name + ":" + formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.GetType().Name + ":" + value,
        };

        private static (SqlDbType Type, object? Value) Literal(CqmLiteralExpression literal)
        {
            var scalar = literal.Type ?? Infer(literal.Value);
            if (literal.Value.ValueKind == JsonValueKind.Null)
            {
                return (SqlDbType.NVarChar, DBNull.Value);
            }

            return scalar switch
            {
                CanonicalScalarType.Boolean => (SqlDbType.Bit, literal.Value.GetBoolean()),
                CanonicalScalarType.Int16 => (SqlDbType.SmallInt, literal.Value.GetInt16()),
                CanonicalScalarType.Int32 => (SqlDbType.Int, literal.Value.GetInt32()),
                CanonicalScalarType.Int64 => (SqlDbType.BigInt, literal.Value.GetInt64()),
                CanonicalScalarType.Decimal => (SqlDbType.Decimal, literal.Value.GetDecimal()),
                CanonicalScalarType.Double => (SqlDbType.Float, FiniteDouble(literal.Value)),
                CanonicalScalarType.String => (SqlDbType.NVarChar, literal.Value.GetString()),
                CanonicalScalarType.Guid => (SqlDbType.UniqueIdentifier, Guid.Parse(literal.Value.GetString()!)),
                CanonicalScalarType.Date => (SqlDbType.Date, DateTime.ParseExact(literal.Value.GetString()!, "yyyy-MM-dd", CultureInfo.InvariantCulture)),
                CanonicalScalarType.Time => (SqlDbType.Time, TimeSpan.Parse(literal.Value.GetString()!, CultureInfo.InvariantCulture)),
                CanonicalScalarType.DateTime => (SqlDbType.DateTime2, DateTime.Parse(literal.Value.GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.None)),
                CanonicalScalarType.DateTimeOffset => (SqlDbType.DateTimeOffset, DateTimeOffset.Parse(literal.Value.GetString()!, CultureInfo.InvariantCulture)),
                CanonicalScalarType.Binary => (SqlDbType.VarBinary, Convert.FromBase64String(literal.Value.GetString()!)),
                CanonicalScalarType.Json => (SqlDbType.NVarChar, literal.Value.GetRawText()),
                _ => (SqlDbType.NVarChar, literal.Value.GetRawText()),
            };
        }

        private static double FiniteDouble(JsonElement value)
        {
            var number = value.GetDouble();
            return double.IsFinite(number)
                ? number
                : throw new SqlServerCompilationException(CqmValidationErrorCodes.LiteralTypeInvalid, "A numeric literal is outside the range of a double.");
        }

        private static CanonicalScalarType Infer(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.True or JsonValueKind.False => CanonicalScalarType.Boolean,
            JsonValueKind.String => CanonicalScalarType.String,
            JsonValueKind.Number when value.TryGetInt32(out _) => CanonicalScalarType.Int32,
            JsonValueKind.Number when value.TryGetInt64(out _) => CanonicalScalarType.Int64,
            JsonValueKind.Number when value.TryGetDecimal(out _) => CanonicalScalarType.Decimal,
            JsonValueKind.Number => CanonicalScalarType.Double,
            _ => CanonicalScalarType.String,
        };

        private static string Quote(string identifier) =>
            string.Concat("[", identifier.Replace("]", "]]", StringComparison.Ordinal), "]");
    }

    private static string Quote(string identifier) =>
        string.Concat("[", identifier.Replace("]", "]]", StringComparison.Ordinal), "]");
}
