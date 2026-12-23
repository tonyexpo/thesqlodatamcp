using System.Globalization;
using System.Text.Json;
using Microsoft.OData.Edm;
using Microsoft.OData.UriParser;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.OData;

/// <summary>A request-level OData failure carrying the HTTP status and a stable, caller-safe code.</summary>
public sealed class ODataRequestException : Exception
{
    public ODataRequestException(int status, string code, string message, string? target = null)
        : base(message)
    {
        Status = status;
        Code = code;
        Target = target;
    }

    public int Status { get; }

    public string Code { get; }

    public string? Target { get; }
}

/// <summary>Stable OData error codes the adapter emits (the OData error <c>code</c> member).</summary>
public static class ODataErrorCodes
{
    public const string NotAcceptable = "odata.notAcceptable";
    public const string MethodNotAllowed = "odata.methodNotAllowed";
    public const string NotFound = "odata.notFound";
    public const string BadRequest = "odata.badRequest";
    public const string NotImplemented = "odata.notImplemented";
    public const string UnsupportedFilter = "odata.unsupportedFilter";
    public const string UnsupportedQueryOption = "odata.unsupportedQueryOption";
    public const string InvalidQueryOption = "odata.invalidQueryOption";
    public const string UriTooLong = "odata.uriTooLong";
    public const string NotReady = "odata.notReady";
    public const string Server = "odata.serverError";
}

/// <summary>
/// Translates a parsed OData <c>$filter</c>/<c>$orderby</c> tree into CQM expressions (ADR 0026). Anything outside the
/// published v1 profile fails with an explicit 501; nothing here builds SQL or accepts caller text as an identifier.
/// </summary>
internal sealed class ODataExpressionTranslator(ODataEntitySet set, string alias)
{
    private readonly Dictionary<string, ODataModelProperty> properties = set.Properties.ToDictionary(static property => property.Name, StringComparer.Ordinal);

    public CqmExpression Translate(SingleValueNode node) => Visit(node, null);

    /// <summary>Translates a <c>$filter</c> root: a condition, so a bare Boolean property or literal becomes <c>x eq true</c>.</summary>
    public CqmExpression TranslateFilter(SingleValueNode node) => Predicate(node);

    public CqmFieldExpression Field(ODataModelProperty property) => new($"{alias}.{property.Field}");

    private CqmExpression Visit(SingleValueNode node, CanonicalScalarType? hint)
    {
        switch (node)
        {
            case ConvertNode convert:
                return convert.Source is ConstantNode converted
                    ? Literal(converted, TargetType(convert.TypeReference) ?? hint)
                    : Visit(convert.Source, hint);

            case ConstantNode constant:
                return Literal(constant, hint);

            case SingleValuePropertyAccessNode access:
                return Property(access);

            case BinaryOperatorNode binary:
                return Binary(binary);

            case UnaryOperatorNode unary:
                return unary.OperatorKind switch
                {
                    UnaryOperatorKind.Not => new CqmOperatorExpression(CqmOperator.Not, [Predicate(unary.Operand)]),
                    UnaryOperatorKind.Negate => new CqmOperatorExpression(CqmOperator.Negate, [Visit(unary.Operand, null)]),
                    _ => throw Unsupported("The unary operator is not supported."),
                };

            case InNode inNode:
                return In(inNode);

            case SingleValueFunctionCallNode function:
                return Function(function);

            default:
                throw Unsupported("The filter expression form is not supported.");
        }
    }

    /// <summary>
    /// A condition position (the filter root and the operands of and/or/not). T-SQL does not accept a bit column or a bound
    /// parameter as a predicate, so a bare Boolean property or literal is spelled <c>x eq true</c>.
    /// </summary>
    private CqmExpression Predicate(SingleValueNode node)
    {
        var inner = node;
        while (inner is ConvertNode convert)
        {
            inner = convert.Source;
        }

        var visited = Visit(node, null);
        return inner is SingleValuePropertyAccessNode or ConstantNode
            ? new CqmOperatorExpression(CqmOperator.Eq, [visited, ODataLiterals.FromClr(true, null)])
            : visited;
    }

    /// <summary>
    /// Flattens a chain of the same logical operator into one n-ary application, so a filter with many terms costs one
    /// expression level (not one per term) against the CQM depth budget. Iterative: the chain can be thousands deep.
    /// </summary>
    private CqmOperatorExpression Junction(BinaryOperatorNode root)
    {
        var kind = root.OperatorKind;
        var operands = new List<SingleValueNode>();
        var pending = new Stack<SingleValueNode>();
        pending.Push(root.Right);
        pending.Push(root.Left);
        while (pending.Count > 0)
        {
            var next = pending.Pop();
            var unwrapped = next;
            while (unwrapped is ConvertNode convert)
            {
                unwrapped = convert.Source;
            }

            if (unwrapped is BinaryOperatorNode child && child.OperatorKind == kind)
            {
                pending.Push(child.Right);
                pending.Push(child.Left);
            }
            else
            {
                operands.Add(next);
            }
        }

        return new CqmOperatorExpression(kind == BinaryOperatorKind.And ? CqmOperator.And : CqmOperator.Or, [.. operands.Select(Predicate)]);
    }

    private CqmOperatorExpression Binary(BinaryOperatorNode node)
    {
        var kind = node.OperatorKind;
        if (kind is BinaryOperatorKind.And or BinaryOperatorKind.Or)
        {
            return Junction(node);
        }

        if (kind is BinaryOperatorKind.Equal or BinaryOperatorKind.NotEqual && (IsNull(node.Left) || IsNull(node.Right)))
        {
            var operand = IsNull(node.Left) ? node.Right : node.Left;
            if (IsNull(node.Left) && IsNull(node.Right))
            {
                throw Unsupported("Comparing two null literals is not supported.");
            }

            return new CqmOperatorExpression(kind == BinaryOperatorKind.Equal ? CqmOperator.IsNull : CqmOperator.IsNotNull, [Visit(operand, null)]);
        }

        var @operator = kind switch
        {
            BinaryOperatorKind.And => CqmOperator.And,
            BinaryOperatorKind.Or => CqmOperator.Or,
            BinaryOperatorKind.Equal => CqmOperator.Eq,
            BinaryOperatorKind.NotEqual => CqmOperator.Ne,
            BinaryOperatorKind.GreaterThan => CqmOperator.Gt,
            BinaryOperatorKind.GreaterThanOrEqual => CqmOperator.Ge,
            BinaryOperatorKind.LessThan => CqmOperator.Lt,
            BinaryOperatorKind.LessThanOrEqual => CqmOperator.Le,
            BinaryOperatorKind.Add => CqmOperator.Add,
            BinaryOperatorKind.Subtract => CqmOperator.Subtract,
            BinaryOperatorKind.Multiply => CqmOperator.Multiply,
            BinaryOperatorKind.Divide => CqmOperator.Divide,
            BinaryOperatorKind.Modulo => CqmOperator.Modulo,
            _ => throw Unsupported("The binary operator is not supported (enumeration 'has' is outside the v1 profile)."),
        };

        // A literal compared with a datetime field takes the field's local-datetime type; everything else keeps its own.
        var leftHint = HintFrom(node.Right);
        var rightHint = HintFrom(node.Left);
        return new CqmOperatorExpression(@operator, [Visit(node.Left, leftHint), Visit(node.Right, rightHint)]);
    }

    private CqmOperatorExpression In(InNode node)
    {
        if (node.Right is not CollectionConstantNode list)
        {
            throw Unsupported("The 'in' operator requires a list of literals.");
        }

        var hint = HintFrom(node.Left);
        var arguments = new List<CqmExpression> { Visit(node.Left, null) };
        foreach (var item in list.Collection)
        {
            if (item.Value is null)
            {
                throw Unsupported("The 'in' list may contain only non-null literals.");
            }

            arguments.Add(Literal(item, hint));
        }

        return new CqmOperatorExpression(CqmOperator.In, arguments);
    }

    private CqmExpression Function(SingleValueFunctionCallNode node)
    {
        var parameters = node.Parameters.OfType<SingleValueNode>().ToArray();
        if (parameters.Length != node.Parameters.Count())
        {
            throw Unsupported("The function arguments are not supported.");
        }

        CqmExpression Arg(int index, CanonicalScalarType? hint = null) => Visit(parameters[index], hint);

        switch (node.Name.ToLowerInvariant())
        {
            case "contains" when parameters.Length == 2:
                return new CqmOperatorExpression(CqmOperator.Contains, [Arg(0), Arg(1)]);
            case "startswith" when parameters.Length == 2:
                return new CqmOperatorExpression(CqmOperator.StartsWith, [Arg(0), Arg(1)]);
            case "endswith" when parameters.Length == 2:
                return new CqmOperatorExpression(CqmOperator.EndsWith, [Arg(0), Arg(1)]);
            case "length" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Length, [Arg(0)]);
            case "tolower" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Lower, [Arg(0)]);
            case "toupper" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Upper, [Arg(0)]);
            case "trim" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Trim, [Arg(0)]);
            case "concat" when parameters.Length == 2:
                return new CqmFunctionExpression(CqmFunction.Concat, [Arg(0), Arg(1)]);
            case "substring" when parameters.Length is 2 or 3:
                return Substring(parameters);
            case "year" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Year, [Arg(0)]);
            case "month" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Month, [Arg(0)]);
            case "day" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Day, [Arg(0)]);
            case "round" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Round, [Arg(0)]);
            case "floor" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Floor, [Arg(0)]);
            case "ceiling" when parameters.Length == 1:
                return new CqmFunctionExpression(CqmFunction.Ceiling, [Arg(0)]);
            default:
                throw Unsupported($"The function '{Safe(node.Name)}' is not part of the v1 profile.");
        }
    }

    private CqmFunctionExpression Substring(SingleValueNode[] parameters)
    {
        // OData is zero-based and the length is optional; the CQM (and SQL) start is one-based with a mandatory length.
        var source = Visit(parameters[0], null);
        var start = Visit(parameters[1], null);
        CqmExpression oneBased = start is CqmLiteralExpression { Value.ValueKind: JsonValueKind.Number } literal && literal.Value.TryGetInt64(out var constantStart)
            ? new CqmLiteralExpression(JsonSerializer.SerializeToElement(constantStart + 1), CanonicalScalarType.Int64)
            : new CqmOperatorExpression(CqmOperator.Add, [start, new CqmLiteralExpression(JsonSerializer.SerializeToElement(1), CanonicalScalarType.Int32)]);
        var length = parameters.Length == 3
            ? Visit(parameters[2], null)
            : new CqmFunctionExpression(CqmFunction.Length, [Visit(parameters[0], null)]);
        return new CqmFunctionExpression(CqmFunction.Substring, [source, oneBased, length]);
    }

    private CqmFieldExpression Property(SingleValuePropertyAccessNode access)
    {
        if (access.Source is not ResourceRangeVariableReferenceNode)
        {
            throw Unsupported("Navigation and nested property access are not part of the v1 profile.");
        }

        if (!properties.TryGetValue(access.Property.Name, out var property))
        {
            throw new ODataRequestException(StatusCodes400, ODataErrorCodes.InvalidQueryOption, "The property is not part of the entity type.");
        }

        return Field(property);
    }

    private CanonicalScalarType? HintFrom(SingleValueNode node)
    {
        while (node is ConvertNode convert)
        {
            node = convert.Source;
        }

        return node is SingleValuePropertyAccessNode access
            && access.Source is ResourceRangeVariableReferenceNode
            && properties.TryGetValue(access.Property.Name, out var property)
            ? property.Type
            : null;
    }

    private static bool IsNull(SingleValueNode node)
    {
        while (node is ConvertNode convert)
        {
            node = convert.Source;
        }

        return node is ConstantNode { Value: null };
    }

    private static CanonicalScalarType? TargetType(IEdmTypeReference? type) => type?.PrimitiveKind() switch
    {
        EdmPrimitiveTypeKind.Int16 => CanonicalScalarType.Int16,
        EdmPrimitiveTypeKind.Int32 => CanonicalScalarType.Int32,
        EdmPrimitiveTypeKind.Int64 => CanonicalScalarType.Int64,
        EdmPrimitiveTypeKind.Decimal => CanonicalScalarType.Decimal,
        EdmPrimitiveTypeKind.Double or EdmPrimitiveTypeKind.Single => CanonicalScalarType.Double,
        _ => null,
    };

    internal const int StatusCodes400 = 400;

    private static CqmLiteralExpression Literal(ConstantNode constant, CanonicalScalarType? hint)
    {
        if (constant.Value is null)
        {
            throw Unsupported("A null literal is only supported in an 'eq null' or 'ne null' comparison.");
        }

        return ODataLiterals.FromClr(constant.Value, hint);
    }

    private static ODataRequestException Unsupported(string message) =>
        new(StatusCodes501, ODataErrorCodes.UnsupportedFilter, message);

    internal const int StatusCodes501 = 501;

    private static string Safe(string text) => text.Length <= 40 && text.All(static character => char.IsAsciiLetterOrDigit(character) || character == '.') ? text : "(unsupported)";
}

/// <summary>Builds typed CQM literals from OData CLR constants using the canonical wire grammar.</summary>
internal static class ODataLiterals
{
    public static CqmLiteralExpression FromClr(object value, CanonicalScalarType? hint)
    {
        try
        {
            return Create(value, hint);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or OverflowException or InvalidCastException)
        {
            throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, "A literal is outside the supported range.");
        }
    }

    private static CqmLiteralExpression Create(object value, CanonicalScalarType? hint)
    {
        switch (value)
        {
            case bool boolean:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(boolean), CanonicalScalarType.Boolean);
            case byte or sbyte or short:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(Convert.ToInt64(value, CultureInfo.InvariantCulture)), CanonicalScalarType.Int16);
            case int integer:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(integer), CanonicalScalarType.Int32);
            case long number:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(number), CanonicalScalarType.Int64);
            case decimal money:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(money), CanonicalScalarType.Decimal);
            case float single:
                return Double(single);
            case double real:
                return Double(real);
            case string text:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(text), CanonicalScalarType.String);
            case Guid guid:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(guid.ToString("D", CultureInfo.InvariantCulture)), CanonicalScalarType.Guid);
#pragma warning disable CS0618 // OData 8.x URI literals are still Edm.Date/TimeOfDay; migrate with ODL 9 (DateOnly/TimeOnly).
            case Date date:
                return new CqmLiteralExpression(
                    JsonSerializer.SerializeToElement(new DateOnly(date.Year, date.Month, date.Day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                    CanonicalScalarType.Date);
            case TimeOfDay time:
                return new CqmLiteralExpression(
                    JsonSerializer.SerializeToElement(new TimeOnly(time.Ticks).ToString("HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
                    CanonicalScalarType.Time);
#pragma warning restore CS0618
            case DateTimeOffset moment when hint == CanonicalScalarType.DateTime:
                return new CqmLiteralExpression(
                    JsonSerializer.SerializeToElement(moment.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture)),
                    CanonicalScalarType.DateTime);
            case DateTimeOffset moment:
                return new CqmLiteralExpression(
                    JsonSerializer.SerializeToElement(moment.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture)),
                    CanonicalScalarType.DateTimeOffset);
            case byte[] bytes:
                return new CqmLiteralExpression(JsonSerializer.SerializeToElement(Convert.ToBase64String(bytes)), CanonicalScalarType.Binary);
            default:
                throw new ODataRequestException(501, ODataErrorCodes.UnsupportedFilter, "The literal type is not supported.");
        }
    }

    private static CqmLiteralExpression Double(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ODataRequestException(400, ODataErrorCodes.InvalidQueryOption, "A non-finite number is not a valid literal.");
        }

        return new CqmLiteralExpression(JsonSerializer.SerializeToElement(value), CanonicalScalarType.Double);
    }
}
