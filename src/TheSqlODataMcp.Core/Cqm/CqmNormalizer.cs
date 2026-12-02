namespace TheSqlODataMcp.Core.Cqm;

/// <summary>
/// Deterministic, semantics-preserving normalization of a CQM expression. The rules are intentionally
/// small: flatten associative logical operators and remove double negation. The result is idempotent and
/// keeps caller literals and field names untouched.
/// </summary>
public static class CqmNormalizer
{
    public static CqmExpression Normalize(CqmExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);

        return expression switch
        {
            CqmOperatorExpression op => NormalizeOperator(op),
            CqmFunctionExpression function => new CqmFunctionExpression(
                function.Function,
                function.Arguments.Select(Normalize).ToArray()),
            CqmAggregateExpression aggregate => new CqmAggregateExpression(
                aggregate.Aggregate,
                aggregate.Expression is null ? null : Normalize(aggregate.Expression),
                aggregate.Distinct),
            _ => expression,
        };
    }

    private static CqmExpression NormalizeOperator(CqmOperatorExpression op)
    {
        var arguments = op.Arguments.Select(Normalize).ToList();

        if (op.Operator == CqmOperator.Not
            && arguments.Count == 1
            && arguments[0] is CqmOperatorExpression { Operator: CqmOperator.Not, Arguments.Count: 1 } inner)
        {
            return Normalize(inner.Arguments[0]);
        }

        if (op.Operator is CqmOperator.And or CqmOperator.Or)
        {
            var flattened = new List<CqmExpression>();
            foreach (var argument in arguments)
            {
                if (argument is CqmOperatorExpression nested && nested.Operator == op.Operator)
                {
                    flattened.AddRange(nested.Arguments);
                }
                else
                {
                    flattened.Add(argument);
                }
            }

            arguments = flattened;
        }

        return new CqmOperatorExpression(op.Operator, arguments);
    }

    public static CqmQuery Normalize(CqmQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new CqmQuery(
            query.From,
            query.Page,
            query.Joins.Select(join => new CqmJoin(
                join.Type,
                join.Source,
                join.On is null ? null : Normalize(join.On),
                join.Relationship)).ToArray(),
            query.Select.Select(item => new CqmSelectItem(Normalize(item.Expression), item.Alias)).ToArray(),
            query.Where is null ? null : Normalize(query.Where),
            query.GroupBy.Select(Normalize).ToArray(),
            query.Having is null ? null : Normalize(query.Having),
            query.OrderBy.Select(item => new CqmOrderBy(Normalize(item.Expression), item.Direction)).ToArray(),
            query.Distinct,
            query.IncludeTotalCount,
            query.Version);
    }
}
