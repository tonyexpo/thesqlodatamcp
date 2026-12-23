using System.Globalization;
using System.Text.Json;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Core.Cqm;

/// <summary>One output column with its inferred canonical type.</summary>
public sealed record TypedOutputColumn(string Alias, CqmType Type, CqmExpression Expression);

public sealed class CqmTypeCheckResult
{
    private CqmTypeCheckResult(IReadOnlyList<TypedOutputColumn> columns, IReadOnlyList<CqmValidationError> errors)
    {
        Columns = columns;
        Errors = errors;
    }

    public bool Succeeded => Errors.Count == 0;

    public IReadOnlyList<TypedOutputColumn> Columns { get; }

    public IReadOnlyList<CqmValidationError> Errors { get; }

    public static CqmTypeCheckResult Success(IReadOnlyList<TypedOutputColumn> columns) => new(columns, []);

    public static CqmTypeCheckResult Failure(IReadOnlyList<CqmValidationError> errors) => new([], errors);
}

/// <summary>
/// Provider-independent CQM type inference. It resolves field types from the bound catalog, infers literal
/// types, applies the v1 numeric/string/temporal rules, and returns typed output columns. It does not
/// normalize or compile.
/// </summary>
public static class CqmTypeChecker
{
    public static CqmTypeCheckResult Check(BoundCqmQuery bound)
    {
        ArgumentNullException.ThrowIfNull(bound);
        var context = new Context(bound);
        var columns = new List<TypedOutputColumn>();

        foreach (var column in bound.OutputColumns)
        {
            var type = Infer(column.Expression, context, $"$.select[{columns.Count}].expression", allowAggregate: true, allowAlias: false);
            var effectiveType = type ?? new CqmType(CanonicalScalarType.Unknown, IsNullable: true);
            columns.Add(new TypedOutputColumn(column.Alias, effectiveType, column.Expression));
            context.SelectTypes[column.Alias] = effectiveType;
        }

        if (bound.Query.Where is not null)
        {
            RequireBoolean(Infer(bound.Query.Where, context, "$.where", allowAggregate: false, allowAlias: false), context, "$.where");
        }

        for (var index = 0; index < bound.Query.GroupBy.Count; index++)
        {
            _ = Infer(bound.Query.GroupBy[index], context, $"$.groupBy[{index}]", allowAggregate: false, allowAlias: false);
        }

        if (bound.Query.Having is not null)
        {
            RequireBoolean(Infer(bound.Query.Having, context, "$.having", allowAggregate: true, allowAlias: true), context, "$.having");
        }

        for (var index = 0; index < bound.Query.OrderBy.Count; index++)
        {
            _ = Infer(bound.Query.OrderBy[index].Expression, context, $"$.orderBy[{index}].expression", allowAggregate: true, allowAlias: true);
        }

        return context.Errors.Count == 0
            ? CqmTypeCheckResult.Success(columns)
            : CqmTypeCheckResult.Failure(context.Errors);
    }

    private sealed class Context(BoundCqmQuery bound)
    {
        public BoundCqmQuery Bound { get; } = bound;

        public List<CqmValidationError> Errors { get; } = [];

        public Dictionary<string, CqmType> SelectTypes { get; } = new(StringComparer.Ordinal);

        public HashSet<string> LeftJoinAliases { get; } = BuildLeftJoinAliases(bound);

        public MergedEntity? Find(string alias) => Bound.FindEntity(alias);

        private static HashSet<string> BuildLeftJoinAliases(BoundCqmQuery bound)
        {
            var aliases = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < bound.Query.Joins.Count; index++)
            {
                if (bound.Query.Joins[index].Type == CqmJoinType.Left)
                {
                    aliases.Add(bound.Sources[index + 1].Alias);
                }
            }

            return aliases;
        }
    }

    private static CqmType? Infer(
        CqmExpression expression,
        Context context,
        string path,
        bool allowAggregate,
        bool allowAlias)
    {
        switch (expression)
        {
            case CqmFieldExpression field:
                return InferField(field, context, path);
            case CqmLiteralExpression literal:
                return InferLiteral(literal);
            case CqmAliasExpression alias:
                if (!allowAlias)
                {
                    return Error(context, CqmValidationErrorCodes.AliasReferenceNotAllowed, $"{path}.alias", "An alias reference is not allowed here.");
                }

                return context.SelectTypes.TryGetValue(alias.Alias, out var type)
                    ? type
                    : Error(context, CqmValidationErrorCodes.AliasReferenceNotFound, $"{path}.alias", $"The alias '{alias.Alias}' does not name a select output.");
            case CqmOperatorExpression op:
                return InferOperator(op, context, path, allowAggregate, allowAlias);
            case CqmFunctionExpression function:
                return InferFunction(function, context, path, allowAggregate, allowAlias);
            case CqmAggregateExpression aggregate:
                return InferAggregate(aggregate, context, path, allowAggregate, allowAlias);
            default:
                return Error(context, CqmValidationErrorCodes.TypeUnknown, path, "The expression form is not supported.");
        }
    }

    private static CqmType? InferField(CqmFieldExpression field, Context context, string path)
    {
        var separator = field.Field.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator == field.Field.Length - 1)
        {
            return Error(context, CqmValidationErrorCodes.FieldReferenceInvalid, $"{path}.field", "A field reference must be alias.field.");
        }

        var entity = context.Find(field.Field[..separator]);
        if (entity is null)
        {
            return Error(context, CqmValidationErrorCodes.UnknownAlias, $"{path}.field", "The source alias is not bound.");
        }

        var name = field.Field[(separator + 1)..];
        var alias = field.Field[..separator];
        var column = entity.Fields.FirstOrDefault(candidate => string.Equals(candidate.Physical.Name, name, StringComparison.Ordinal));
        if (column is null)
        {
            return Error(context, CqmValidationErrorCodes.FieldNotFound, $"{path}.field", $"The field '{name}' does not exist on '{entity.Physical.Identity}'.");
        }

        if (column.Physical.CanonicalType == CanonicalScalarType.Unknown)
        {
            // Defence in depth for a manually constructed bound query: unknown-typed fields are never usable.
            return Error(context, CqmValidationErrorCodes.TypeUnknown, $"{path}.field", $"The field '{name}' on '{entity.Physical.Identity}' has an unsupported scalar type and cannot be used.");
        }

        return new CqmType(column.Physical.CanonicalType, column.Physical.IsNullable || context.LeftJoinAliases.Contains(alias));
    }

    private static CqmType InferLiteral(CqmLiteralExpression literal)
    {
        if (literal.Type is { } declared)
        {
            return new CqmType(declared, literal.Value.ValueKind == JsonValueKind.Null);
        }

        return literal.Value.ValueKind switch
        {
            JsonValueKind.Null => new CqmType(CanonicalScalarType.Unknown, IsNullable: true),
            JsonValueKind.True or JsonValueKind.False => new CqmType(CanonicalScalarType.Boolean, IsNullable: false),
            JsonValueKind.String => new CqmType(CanonicalScalarType.String, IsNullable: false),
            JsonValueKind.Number when literal.Value.TryGetInt64(out _) => new CqmType(CanonicalScalarType.Int64, IsNullable: false),
            JsonValueKind.Number when literal.Value.TryGetDecimal(out _) => new CqmType(CanonicalScalarType.Decimal, IsNullable: false),
            JsonValueKind.Number => new CqmType(CanonicalScalarType.Double, IsNullable: false),
            JsonValueKind.Array or JsonValueKind.Object => new CqmType(CanonicalScalarType.Json, IsNullable: false),
            _ => new CqmType(CanonicalScalarType.Unknown, IsNullable: true),
        };
    }

    private static CqmType? InferOperator(
        CqmOperatorExpression op,
        Context context,
        string path,
        bool allowAggregate,
        bool allowAlias)
    {
        var arguments = new CqmType?[op.Arguments.Count];
        for (var index = 0; index < op.Arguments.Count; index++)
        {
            arguments[index] = Infer(op.Arguments[index], context, $"{path}.arguments[{index}]", allowAggregate, allowAlias);
            if (arguments[index] is null)
            {
                return null;
            }
        }

        var types = arguments.Select(type => type!).ToArray();
        var nullable = types.Any(type => type.IsNullable);

        switch (op.Operator)
        {
            case CqmOperator.And:
            case CqmOperator.Or:
                if (types.Length < 2 || types.Any(type => !IsBoolean(type)))
                {
                    return Mismatch(context, path, "Logical operators require at least two boolean arguments.");
                }

                return new CqmType(CanonicalScalarType.Boolean, nullable);

            case CqmOperator.Not:
                if (types.Length != 1 || !IsBoolean(types[0]))
                {
                    return Mismatch(context, path, "not requires one boolean argument.");
                }

                return new CqmType(CanonicalScalarType.Boolean, nullable);

            case CqmOperator.Eq:
            case CqmOperator.Ne:
                return Compatible(types[0], types[1])
                    ? new CqmType(CanonicalScalarType.Boolean, nullable)
                    : Mismatch(context, path, "The comparison operands have incompatible types.");

            case CqmOperator.Gt:
            case CqmOperator.Ge:
            case CqmOperator.Lt:
            case CqmOperator.Le:
                return IsComparable(types[0]) && Compatible(types[0], types[1])
                    ? new CqmType(CanonicalScalarType.Boolean, nullable)
                    : Mismatch(context, path, "The comparison operands are not order-comparable.");

            case CqmOperator.In:
            case CqmOperator.NotIn:
                if (types.Length < 2 || types.Skip(1).Any(type => !Compatible(types[0], type)))
                {
                    return Mismatch(context, path, "in/notIn require compatible values.");
                }

                return new CqmType(CanonicalScalarType.Boolean, nullable);

            case CqmOperator.Between:
                return types.Length == 3 && IsComparable(types[0]) && Compatible(types[0], types[1]) && Compatible(types[0], types[2])
                    ? new CqmType(CanonicalScalarType.Boolean, nullable)
                    : Mismatch(context, path, "between requires three compatible comparable values.");

            case CqmOperator.IsNull:
            case CqmOperator.IsNotNull:
                return types.Length == 1
                    ? new CqmType(CanonicalScalarType.Boolean, IsNullable: false)
                    : Mismatch(context, path, "isNull/isNotNull require one argument.");

            case CqmOperator.Contains:
            case CqmOperator.StartsWith:
            case CqmOperator.EndsWith:
                return types.Length == 2 && types.All(IsString)
                    ? new CqmType(CanonicalScalarType.Boolean, nullable)
                    : Mismatch(context, path, "String predicates require two string arguments.");

            case CqmOperator.Add:
            case CqmOperator.Subtract:
            case CqmOperator.Multiply:
            case CqmOperator.Divide:
            case CqmOperator.Modulo:
                if (types.Length != 2 || types.Any(type => !type.IsNumeric))
                {
                    return Mismatch(context, path, "Arithmetic requires two numeric arguments.");
                }

                var arithmetic = Promote(types[0], types[1]);
                return new CqmType(arithmetic.Scalar, nullable);

            case CqmOperator.Negate:
                return types.Length == 1 && types[0].IsNumeric
                    ? new CqmType(types[0].Scalar, nullable)
                    : Mismatch(context, path, "negate requires one numeric argument.");

            default:
                return Error(context, CqmValidationErrorCodes.CapabilityUnsupported, path, $"The operator '{op.Operator}' is not supported.");
        }
    }

    private static CqmType? InferFunction(
        CqmFunctionExpression function,
        Context context,
        string path,
        bool allowAggregate,
        bool allowAlias)
    {
        var types = new CqmType?[function.Arguments.Count];
        for (var index = 0; index < function.Arguments.Count; index++)
        {
            types[index] = Infer(function.Arguments[index], context, $"{path}.arguments[{index}]", allowAggregate, allowAlias);
            if (types[index] is null)
            {
                return null;
            }
        }

        var values = types.Select(type => type!).ToArray();
        var nullable = values.Any(type => type.IsNullable);
        return function.Function switch
        {
            CqmFunction.Lower or CqmFunction.Upper or CqmFunction.Trim =>
                OneString(values, path, context, nullable),
            CqmFunction.Length =>
                OneString(values, path, context, nullable) is null ? null : new CqmType(CanonicalScalarType.Int32, nullable),
            CqmFunction.Concat =>
                values.Length > 0 && values.All(IsString) ? new CqmType(CanonicalScalarType.String, nullable) : Mismatch(context, path, "concat requires string arguments."),
            CqmFunction.Substring =>
                values.Length == 3 && IsString(values[0]) && IsInteger(values[1]) && IsInteger(values[2])
                    ? new CqmType(CanonicalScalarType.String, nullable)
                    : Mismatch(context, path, "substring requires (string, integer, integer)."),
            CqmFunction.Year or CqmFunction.Month or CqmFunction.Day =>
                values.Length == 1 && IsTemporal(values[0]) ? new CqmType(CanonicalScalarType.Int32, nullable) : Mismatch(context, path, "year/month/day require a temporal argument."),
            CqmFunction.DateTrunc =>
                values.Length == 2 && IsValidDateTruncUnit(function.Arguments[0]) && IsTemporal(values[1]) && values[1].Scalar != CanonicalScalarType.Time
                    ? new CqmType(values[1].Scalar == CanonicalScalarType.DateTimeOffset ? CanonicalScalarType.DateTime : values[1].Scalar, nullable)
                    : Error(context, CqmValidationErrorCodes.CapabilityUnsupported, path, "dateTrunc requires a supported literal unit and a date/datetime/datetimeoffset argument."),
            CqmFunction.Round =>
                (values.Length is 1 or 2) && values[0].IsNumeric && (values.Length == 1 || IsInteger(values[1]))
                    ? new CqmType(values[0].Scalar, nullable)
                    : Mismatch(context, path, "round requires a numeric value and an optional integer precision."),
            CqmFunction.Floor or CqmFunction.Ceiling or CqmFunction.Absolute =>
                values.Length == 1 && values[0].IsNumeric ? new CqmType(values[0].Scalar, nullable) : Mismatch(context, path, "floor/ceiling/absolute require one numeric argument."),
            CqmFunction.Coalesce => Coalesce(values, context, path),
            _ => Error(context, CqmValidationErrorCodes.CapabilityUnsupported, path, $"The function '{function.Function}' is not supported."),
        };
    }

    private static CqmType? InferAggregate(
        CqmAggregateExpression aggregate,
        Context context,
        string path,
        bool allowAggregate,
        bool allowAlias)
    {
        if (!allowAggregate)
        {
            return Error(context, CqmValidationErrorCodes.AggregateNotAllowedHere, path, "An aggregate is not allowed in this position.");
        }

        if (aggregate.Aggregate == CqmAggregate.Count)
        {
            if (aggregate.Expression is not null)
            {
                _ = Infer(aggregate.Expression, context, $"{path}.expression", allowAggregate, allowAlias);
            }

            return new CqmType(CanonicalScalarType.Int64, IsNullable: false);
        }

        if (aggregate.Expression is null)
        {
            return Mismatch(context, path, "This aggregate requires an expression.");
        }

        var argument = Infer(aggregate.Expression, context, $"{path}.expression", allowAggregate: false, allowAlias);
        if (argument is null)
        {
            return null;
        }

        return aggregate.Aggregate switch
        {
            CqmAggregate.Sum when argument.IsNumeric => new CqmType(
                argument.IsInteger ? CanonicalScalarType.Int64 : argument.Scalar,
                argument.IsNullable),
            CqmAggregate.Average when argument.IsNumeric => new CqmType(
                argument.Scalar == CanonicalScalarType.Double ? CanonicalScalarType.Double : CanonicalScalarType.Decimal,
                argument.IsNullable),
            CqmAggregate.Minimum or CqmAggregate.Maximum when IsComparable(argument) => argument,
            _ => Mismatch(context, path, $"The aggregate '{aggregate.Aggregate}' does not accept this argument type."),
        };
    }

    private static CqmType? OneString(CqmType[] values, string path, Context context, bool nullable) =>
        values.Length == 1 && IsString(values[0])
            ? new CqmType(CanonicalScalarType.String, nullable)
            : Mismatch(context, path, "This function requires one string argument.");

    private static bool IsBoolean(CqmType type) => type.Scalar is CanonicalScalarType.Boolean or CanonicalScalarType.Unknown;

    private static bool IsString(CqmType type) => type.Scalar == CanonicalScalarType.String;

    private static bool IsInteger(CqmType type) => type.IsInteger;

    private static bool IsTemporal(CqmType type) => type.IsTemporal;

    private static bool IsComparable(CqmType type) =>
        type.IsNumeric || type.IsTemporal || type.Scalar is CanonicalScalarType.String or CanonicalScalarType.Guid;

    private static readonly HashSet<string> DateTruncUnits = new(StringComparer.Ordinal)
    {
        "year", "quarter", "month", "week", "day", "hour", "minute", "second",
    };

    private static bool IsValidDateTruncUnit(CqmExpression expression) =>
        expression is CqmLiteralExpression { Value.ValueKind: JsonValueKind.String } literal
        && DateTruncUnits.Contains(literal.Value.GetString()!.ToLowerInvariant());

    private static CqmType? Coalesce(CqmType[] values, Context context, string path)
    {
        if (values.Length == 0 || values.Skip(1).Any(type => !Compatible(values[0], type)))
        {
            return Mismatch(context, path, "coalesce requires compatible arguments.");
        }

        var scalar = values[0].Scalar;
        if (values.All(type => type.IsNumeric))
        {
            scalar = values.Aggregate((left, right) => Promote(left, right)).Scalar;
        }

        return new CqmType(scalar, values.All(type => type.IsNullable));
    }

    private static bool Compatible(CqmType left, CqmType right)
    {
        if (left.Scalar == CanonicalScalarType.Unknown || right.Scalar == CanonicalScalarType.Unknown)
        {
            return true;
        }

        if (left.IsNumeric && right.IsNumeric)
        {
            return true;
        }

        return left.Scalar == right.Scalar;
    }

    private static CqmType Promote(CqmType left, CqmType right)
    {
        if (left.Scalar == CanonicalScalarType.Double || right.Scalar == CanonicalScalarType.Double)
        {
            return new CqmType(CanonicalScalarType.Double, left.IsNullable || right.IsNullable);
        }

        if (left.Scalar == CanonicalScalarType.Decimal || right.Scalar == CanonicalScalarType.Decimal)
        {
            return new CqmType(CanonicalScalarType.Decimal, left.IsNullable || right.IsNullable);
        }

        return new CqmType(CanonicalScalarType.Int64, left.IsNullable || right.IsNullable);
    }

    private static void RequireBoolean(CqmType? type, Context context, string path)
    {
        if (type is not null && !IsBoolean(type))
        {
            _ = Mismatch(context, path, "A filter must be boolean.");
        }
    }

    private static CqmType? Mismatch(Context context, string path, string message) =>
        Error(context, CqmValidationErrorCodes.TypeMismatch, path, message);

    private static CqmType? Error(Context context, string code, string path, string message)
    {
        context.Errors.Add(new CqmValidationError(code, path, message));
        return null;
    }
}
