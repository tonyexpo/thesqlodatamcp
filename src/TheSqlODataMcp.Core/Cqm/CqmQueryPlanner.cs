using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Core.Cqm;

/// <summary>A normalized, typed, catalog-bound query ready for a provider compiler.</summary>
public sealed class CqmPlan
{
    internal CqmPlan(BoundCqmQuery bound, CqmQuery query, bool isAnalytical, IReadOnlyList<TypedOutputColumn> columns)
    {
        Bound = bound;
        Query = query;
        IsAnalytical = isAnalytical;
        Columns = columns;
    }

    public BoundCqmQuery Bound { get; }

    /// <summary>The normalized query the compiler consumes.</summary>
    public CqmQuery Query { get; }

    public bool IsAnalytical { get; }

    public IReadOnlyList<TypedOutputColumn> Columns { get; }

    public long RevisionId => Bound.RevisionId;
}

public sealed class CqmPlanResult
{
    private CqmPlanResult(CqmPlan? plan, IReadOnlyList<CqmValidationError> errors)
    {
        Plan = plan;
        Errors = errors;
    }

    public bool Succeeded => Plan is not null;

    public CqmPlan? Plan { get; }

    public IReadOnlyList<CqmValidationError> Errors { get; }

    public static CqmPlanResult Success(CqmPlan plan) => new(plan, []);

    public static CqmPlanResult Failure(IReadOnlyList<CqmValidationError> errors) => new(null, errors);
}

/// <summary>
/// The last catalog-aware validation step before SQL compilation: analytical shape, group-by completeness,
/// and explicit-join connectivity. Join priority itself was already resolved by <see cref="CqmBinder"/>.
/// </summary>
public static class CqmQueryPlanner
{
    public static CqmPlanResult Plan(BoundCqmQuery bound)
    {
        ArgumentNullException.ThrowIfNull(bound);
        var typeCheck = CqmTypeChecker.Check(bound);
        if (!typeCheck.Succeeded)
        {
            return CqmPlanResult.Failure(typeCheck.Errors);
        }

        var errors = new List<CqmValidationError>();
        for (var index = 0; index < bound.Query.OrderBy.Count; index++)
        {
            if (bound.Query.OrderBy[index].Expression is CqmLiteralExpression)
            {
                errors.Add(new CqmValidationError(
                    CqmValidationErrorCodes.CapabilityUnsupported,
                    $"$.orderBy[{index}].expression",
                    "A literal cannot be used as an order key."));
            }
        }

        var analytical = IsAnalytical(bound.Query);
        ValidateDistinctOrder(bound.Query, errors);
        ValidateGrouping(bound.Query, analytical, errors);
        ValidateJoins(bound.Query, errors);
        if (errors.Count > 0)
        {
            return CqmPlanResult.Failure(errors);
        }

        return CqmPlanResult.Success(new CqmPlan(bound, CqmNormalizer.Normalize(bound.Query), analytical, typeCheck.Columns));
    }

    /// <summary>
    /// SELECT DISTINCT can only be ordered by what it returns (SQL Server error 145). Reported here as a stable validation error
    /// instead of a generic execution failure. An empty projection selects every field of the source, so it is not checked.
    /// </summary>
    private static void ValidateDistinctOrder(CqmQuery query, List<CqmValidationError> errors)
    {
        if (!query.Distinct || query.Select.Count == 0)
        {
            return;
        }

        for (var index = 0; index < query.OrderBy.Count; index++)
        {
            var expression = query.OrderBy[index].Expression;
            if (expression is CqmLiteralExpression or CqmAliasExpression)
            {
                continue;
            }

            if (!query.Select.Any(item => StructuralEquals(item.Expression, expression)))
            {
                errors.Add(new CqmValidationError(
                    CqmValidationErrorCodes.DistinctOrderNotSelected,
                    $"$.orderBy[{index}].expression",
                    "A distinct query can only be ordered by an expression it selects."));
            }
        }
    }

    private static bool IsAnalytical(CqmQuery query) =>
        query.GroupBy.Count > 0
        || query.Select.Any(item => ContainsAggregate(item.Expression))
        || query.Having is not null
        || query.OrderBy.Any(item => ContainsAggregate(item.Expression));

    private static bool ContainsAggregate(CqmExpression expression) => expression switch
    {
        CqmAggregateExpression => true,
        CqmOperatorExpression op => op.Arguments.Any(ContainsAggregate),
        CqmFunctionExpression function => function.Arguments.Any(ContainsAggregate),
        _ => false,
    };

    private static void ValidateGrouping(CqmQuery query, bool analytical, List<CqmValidationError> errors)
    {
        if (!analytical)
        {
            return;
        }

        if (query.Select.Count == 0)
        {
            errors.Add(new CqmValidationError(
                CqmValidationErrorCodes.GroupByIncomplete,
                "$.select",
                "An analytical query requires an explicit projection."));
            return;
        }

        for (var index = 0; index < query.Select.Count; index++)
        {
            var expression = query.Select[index].Expression;
            if (!ContainsAggregate(expression) && !query.GroupBy.Any(group => StructuralEquals(group, expression)))
            {
                errors.Add(new CqmValidationError(
                    CqmValidationErrorCodes.GroupByIncomplete,
                    $"$.select[{index}].expression",
                    "A selected non-aggregate expression must appear in groupBy."));
            }
        }

        for (var index = 0; index < query.OrderBy.Count; index++)
        {
            var expression = query.OrderBy[index].Expression;
            if (ContainsAggregate(expression))
            {
                continue;
            }

            if (expression is CqmAliasExpression alias)
            {
                var selected = query.Select.FirstOrDefault(item => string.Equals(item.Alias, alias.Alias, StringComparison.Ordinal));
                if (selected is not null && !ContainsAggregate(selected.Expression)
                    && !query.GroupBy.Any(group => StructuralEquals(group, selected.Expression)))
                {
                    errors.Add(new CqmValidationError(
                        CqmValidationErrorCodes.GroupByIncomplete,
                        $"$.orderBy[{index}].expression.alias",
                        "An ordered alias must resolve to an aggregate or a grouped expression."));
                }
            }
            else if (!query.GroupBy.Any(group => StructuralEquals(group, expression)))
            {
                errors.Add(new CqmValidationError(
                    CqmValidationErrorCodes.GroupByIncomplete,
                    $"$.orderBy[{index}].expression",
                    "An ordered non-aggregate expression must appear in groupBy."));
            }
        }

        if (query.Having is not null)
        {
            ValidateGroupedReferences(query, query.Having, "$.having", errors);
        }
    }

    private static void ValidateGroupedReferences(CqmQuery query, CqmExpression expression, string path, List<CqmValidationError> errors)
    {
        switch (expression)
        {
            case CqmAggregateExpression:
                return;
            case CqmAliasExpression alias:
                var selected = query.Select.FirstOrDefault(item => string.Equals(item.Alias, alias.Alias, StringComparison.Ordinal));
                if (selected is not null && !ContainsAggregate(selected.Expression))
                {
                    ValidateGroupedReferences(query, selected.Expression, $"{path}.alias", errors);
                }

                return;
            case CqmFieldExpression field:
                if (!query.GroupBy.Any(group => StructuralEquals(group, field)))
                {
                    errors.Add(new CqmValidationError(
                        CqmValidationErrorCodes.GroupByIncomplete,
                        $"{path}.field",
                        $"The field '{field.Field}' must appear in groupBy."));
                }

                return;
            case CqmOperatorExpression op:
                for (var index = 0; index < op.Arguments.Count; index++)
                {
                    ValidateGroupedReferences(query, op.Arguments[index], $"{path}.arguments[{index}]", errors);
                }

                return;
            case CqmFunctionExpression function:
                for (var index = 0; index < function.Arguments.Count; index++)
                {
                    ValidateGroupedReferences(query, function.Arguments[index], $"{path}.arguments[{index}]", errors);
                }

                return;
        }
    }

    private static void ValidateJoins(CqmQuery query, List<CqmValidationError> errors)
    {
        var availableAliases = new List<string> { query.From.Alias };
        for (var index = 0; index < query.Joins.Count; index++)
        {
            var join = query.Joins[index];
            var path = $"$.joins[{index}].on";
            if (join.On is not null)
            {
                var equalities = new List<CqmOperatorExpression>();
                CollectEqualities(join.On, equalities);
                if (equalities.Count == 0)
                {
                    errors.Add(new CqmValidationError(
                        CqmValidationErrorCodes.JoinShapeInvalid,
                        path,
                        "An explicit join condition must be equality or a conjunction of equalities."));
                }

                foreach (var equality in equalities)
                {
                    var left = equality.Arguments[0] as CqmFieldExpression;
                    var right = equality.Arguments[1] as CqmFieldExpression;
                    if (left is null || right is null)
                    {
                        errors.Add(new CqmValidationError(
                            CqmValidationErrorCodes.JoinShapeInvalid,
                            path,
                            "A join equality must compare two field references."));
                        continue;
                    }

                    var leftAlias = AliasOf(left.Field);
                    var rightAlias = AliasOf(right.Field);
                    var referencesJoined = string.Equals(leftAlias, join.Source.Alias, StringComparison.Ordinal)
                        || string.Equals(rightAlias, join.Source.Alias, StringComparison.Ordinal);
                    var referencesEarlier = availableAliases.Contains(leftAlias, StringComparer.Ordinal)
                        || availableAliases.Contains(rightAlias, StringComparer.Ordinal);
                    var bothJoined = string.Equals(leftAlias, join.Source.Alias, StringComparison.Ordinal)
                        && string.Equals(rightAlias, join.Source.Alias, StringComparison.Ordinal);
                    if (!referencesJoined || !referencesEarlier || bothJoined)
                    {
                        errors.Add(new CqmValidationError(
                            CqmValidationErrorCodes.JoinShapeInvalid,
                            path,
                            $"Join '{join.Source.Alias}' must compare a field on the joined source with an earlier source."));
                    }
                }
            }

            if (availableAliases.Contains(join.Source.Alias, StringComparer.Ordinal))
            {
                errors.Add(new CqmValidationError(
                    CqmValidationErrorCodes.DuplicateAlias,
                    $"$.joins[{index}].source.alias",
                    $"The source alias '{join.Source.Alias}' is already in scope."));
            }
            else
            {
                availableAliases.Add(join.Source.Alias);
            }
        }
    }

    private static void CollectEqualities(CqmExpression expression, List<CqmOperatorExpression> equalities)
    {
        if (expression is CqmOperatorExpression { Operator: CqmOperator.And } conjunction)
        {
            foreach (var argument in conjunction.Arguments)
            {
                CollectEqualities(argument, equalities);
            }
        }
        else if (expression is CqmOperatorExpression { Operator: CqmOperator.Eq, Arguments.Count: 2 } equality)
        {
            equalities.Add(equality);
        }
    }

    private static string AliasOf(string field)
    {
        var separator = field.IndexOf('.', StringComparison.Ordinal);
        return separator <= 0 ? field : field[..separator];
    }

    private static bool StructuralEquals(CqmExpression left, CqmExpression right) => (left, right) switch
    {
        (CqmFieldExpression a, CqmFieldExpression b) => string.Equals(a.Field, b.Field, StringComparison.Ordinal),
        (CqmAliasExpression a, CqmAliasExpression b) => string.Equals(a.Alias, b.Alias, StringComparison.Ordinal),
        (CqmLiteralExpression a, CqmLiteralExpression b) => a.Value.GetRawText() == b.Value.GetRawText() && a.Type == b.Type,
        (CqmOperatorExpression a, CqmOperatorExpression b) => a.Operator == b.Operator
            && a.Arguments.Count == b.Arguments.Count
            && a.Arguments.Zip(b.Arguments).All(pair => StructuralEquals(pair.First, pair.Second)),
        (CqmFunctionExpression a, CqmFunctionExpression b) => a.Function == b.Function
            && a.Arguments.Count == b.Arguments.Count
            && a.Arguments.Zip(b.Arguments).All(pair => StructuralEquals(pair.First, pair.Second)),
        (CqmAggregateExpression a, CqmAggregateExpression b) => a.Aggregate == b.Aggregate
            && a.Distinct == b.Distinct
            && (a.Expression is null ? b.Expression is null : b.Expression is not null && StructuralEquals(a.Expression, b.Expression)),
        _ => false,
    };
}
