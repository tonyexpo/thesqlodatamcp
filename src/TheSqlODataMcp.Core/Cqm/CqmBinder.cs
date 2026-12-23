using System.Globalization;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Core.Cqm;

/// <summary>
/// Resolves a structurally valid <see cref="CqmQuery"/> against one <see cref="ICatalogSnapshot"/>. It binds
/// the root and join sources, every field reference and select alias, the output columns and the page budget.
/// It never builds a source identifier from request text: the entity reference is looked up in the exposed
/// catalog view, and a hidden entity is indistinguishable from an absent one.
/// </summary>
public static class CqmBinder
{
    public static CqmBindResult Bind(CqmQuery query, ICatalogSnapshot snapshot, CqmQueryLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(snapshot);
        limits ??= CqmQueryLimits.Default;

        if (limits.MaxRows <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limits), "Query limits must be positive.");
        }

        var structural = CqmValidator.Validate(query);
        if (structural.Count > 0)
        {
            return CqmBindResult.Failure(structural);
        }

        var errors = new List<CqmValidationError>();
        ValidateLimits(query, limits, errors);
        if (errors.Count > 0)
        {
            return CqmBindResult.Failure(errors);
        }

        var sources = new List<BoundSource>();
        var from = ResolveEntity(query.From.Entity, "$.from.entity", snapshot, errors);
        if (from is null)
        {
            return CqmBindResult.Failure(errors);
        }

        sources.Add(new BoundSource(query.From.Alias, from));
        for (var index = 0; index < query.Joins.Count; index++)
        {
            var join = query.Joins[index];
            var path = string.Create(CultureInfo.InvariantCulture, $"$.joins[{index}]");
            var joined = ResolveEntity(join.Source.Entity, $"{path}.source.entity", snapshot, errors);
            if (joined is null)
            {
                continue;
            }

            string? relationshipName = null;
            if (join.On is null)
            {
                relationshipName = ResolveRelationship(sources, joined, join.Relationship, path, errors);
            }

            sources.Add(new BoundSource(join.Source.Alias, joined, relationshipName));
            if (join.On is not null)
            {
                BindExpression(join.On, $"{path}.on", sources, SelectAliases(query), errors);
            }
        }

        if (errors.Count > 0)
        {
            return CqmBindResult.Failure(errors);
        }

        var selectAliases = SelectAliases(query);
        for (var index = 0; index < query.Select.Count; index++)
        {
            BindExpression(
                query.Select[index].Expression,
                string.Create(CultureInfo.InvariantCulture, $"$.select[{index}].expression"),
                sources,
                selectAliases,
                errors);
        }

        if (query.Where is not null)
        {
            BindExpression(query.Where, "$.where", sources, selectAliases, errors);
        }

        for (var index = 0; index < query.GroupBy.Count; index++)
        {
            BindExpression(
                query.GroupBy[index],
                string.Create(CultureInfo.InvariantCulture, $"$.groupBy[{index}]"),
                sources,
                selectAliases,
                errors);
        }

        if (query.Having is not null)
        {
            BindExpression(query.Having, "$.having", sources, selectAliases, errors);
        }

        for (var index = 0; index < query.OrderBy.Count; index++)
        {
            BindExpression(
                query.OrderBy[index].Expression,
                string.Create(CultureInfo.InvariantCulture, $"$.orderBy[{index}].expression"),
                sources,
                selectAliases,
                errors);
        }

        if (errors.Count > 0)
        {
            return CqmBindResult.Failure(errors);
        }

        var outputColumns = query.Select.Count > 0
            ? query.Select.Select(static item => new BoundOutputColumn(item.Alias, item.Expression)).ToArray()
            : from.Fields
                .OrderBy(static field => field.Physical.Ordinal)
                .Select(field => new BoundOutputColumn(
                    field.Physical.Name,
                    new CqmFieldExpression($"{query.From.Alias}.{field.Physical.Name}")))
                .ToArray();

        return CqmBindResult.Success(new BoundCqmQuery(snapshot, query, sources, outputColumns));
    }

    private static MergedEntity? ResolveEntity(
        string reference,
        string path,
        ICatalogSnapshot snapshot,
        List<CqmValidationError> errors)
    {
        var separator = reference.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator == reference.Length - 1
            || string.IsNullOrWhiteSpace(reference[..separator]) || string.IsNullOrWhiteSpace(reference[(separator + 1)..]))
        {
            errors.Add(new CqmValidationError(
                CqmValidationErrorCodes.EntityReferenceInvalid,
                path,
                $"The entity reference '{reference}' must be schema.object."));
            return null;
        }

        var identity = new PhysicalObjectIdentity(reference[..separator], reference[(separator + 1)..]);
        var entity = snapshot.View.FindEntity(identity);
        if (entity is null)
        {
            // A hidden entity and an absent one produce the same error on purpose.
            errors.Add(new CqmValidationError(
                CqmValidationErrorCodes.EntityNotFound,
                path,
                $"The entity '{reference}' does not resolve to an exposed catalog entity."));
        }

        return entity;
    }

    private static string? ResolveRelationship(
        IReadOnlyList<BoundSource> sources,
        MergedEntity joined,
        string? requestedName,
        string path,
        List<CqmValidationError> errors)
    {
        var candidates = sources
            .SelectMany(source => source.Entity.Relationships.Select(relationship => (Source: source, Relationship: relationship)))
            .Where(candidate => candidate.Relationship.Target.Equals(joined.Physical.Identity))
            .Where(candidate => requestedName is null
                || string.Equals(candidate.Relationship.Name, requestedName, StringComparison.Ordinal))
            .ToArray();

        if (candidates.Length == 1)
        {
            return candidates[0].Relationship.Name;
        }

        var candidateNames = string.Join(
            ", ",
            candidates.Select(candidate => $"{candidate.Source.Alias}.{candidate.Relationship.Name}").Order(StringComparer.Ordinal));
        if (requestedName is not null)
        {
            errors.Add(new CqmValidationError(
                candidates.Length == 0
                    ? CqmValidationErrorCodes.RelationshipNotFound
                    : CqmValidationErrorCodes.RelationshipAmbiguous,
                $"{path}.relationship",
                candidates.Length == 0
                    ? $"The relationship '{requestedName}' does not resolve between the joined entities."
                    : $"The relationship '{requestedName}' is ambiguous; candidates: {candidateNames}."));
        }
        else
        {
            errors.Add(new CqmValidationError(
                candidates.Length == 0
                    ? CqmValidationErrorCodes.RelationshipNotFound
                    : CqmValidationErrorCodes.RelationshipAmbiguous,
                path,
                candidates.Length == 0
                    ? "No catalog relationship connects the joined source to an earlier source."
                    : $"The automatic relationship is ambiguous; candidates: {candidateNames}."));
        }

        return null;
    }

    private static HashSet<string> SelectAliases(CqmQuery query) =>
        new(query.Select.Select(static item => item.Alias), StringComparer.Ordinal);

    private static void BindExpression(
        CqmExpression expression,
        string path,
        IReadOnlyList<BoundSource> sources,
        HashSet<string> selectAliases,
        List<CqmValidationError> errors)
    {
        switch (expression)
        {
            case CqmFieldExpression field:
                BindField(field, path, sources, errors);
                break;

            case CqmAliasExpression alias:
                if (!selectAliases.Contains(alias.Alias))
                {
                    errors.Add(new CqmValidationError(
                        CqmValidationErrorCodes.AliasReferenceNotFound,
                        $"{path}.alias",
                        $"The alias '{alias.Alias}' does not name a select output."));
                }

                break;

            case CqmOperatorExpression op:
                for (var index = 0; index < op.Arguments.Count; index++)
                {
                    BindExpression(
                        op.Arguments[index],
                        string.Create(CultureInfo.InvariantCulture, $"{path}.arguments[{index}]"),
                        sources,
                        selectAliases,
                        errors);
                }

                break;

            case CqmFunctionExpression function:
                for (var index = 0; index < function.Arguments.Count; index++)
                {
                    BindExpression(
                        function.Arguments[index],
                        string.Create(CultureInfo.InvariantCulture, $"{path}.arguments[{index}]"),
                        sources,
                        selectAliases,
                        errors);
                }

                break;

            case CqmAggregateExpression { Expression: not null } aggregate:
                BindExpression(aggregate.Expression, $"{path}.expression", sources, selectAliases, errors);
                break;
        }
    }

    private static void BindField(
        CqmFieldExpression field,
        string path,
        IReadOnlyList<BoundSource> sources,
        List<CqmValidationError> errors)
    {
        var separator = field.Field.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator == field.Field.Length - 1)
        {
            errors.Add(new CqmValidationError(
                CqmValidationErrorCodes.FieldReferenceInvalid,
                $"{path}.field",
                $"The field reference '{field.Field}' must be alias.field."));
            return;
        }

        var alias = field.Field[..separator];
        var name = field.Field[(separator + 1)..];
        var source = sources.FirstOrDefault(candidate => string.Equals(candidate.Alias, alias, StringComparison.Ordinal));
        if (source is null)
        {
            errors.Add(new CqmValidationError(
                CqmValidationErrorCodes.UnknownAlias,
                $"{path}.field",
                $"The field reference '{field.Field}' names an unknown source alias."));
            return;
        }

        var boundField = source.Entity.Fields.FirstOrDefault(candidate => string.Equals(candidate.Physical.Name, name, StringComparison.Ordinal));
        if (boundField is null)
        {
            errors.Add(new CqmValidationError(
                CqmValidationErrorCodes.FieldNotFound,
                $"{path}.field",
                $"The field '{name}' does not exist on the exposed entity '{source.Entity.Physical.Identity}'."));
            return;
        }

        if (boundField.Physical.CanonicalType == CanonicalScalarType.Unknown)
        {
            // Unknown-typed columns (xml, sql_variant, hierarchyid, spatial, unmapped user types) cannot be read with the
            // bounded scalar readers; reject them before planning so no adapter can materialize an unbounded value.
            errors.Add(new CqmValidationError(
                CqmValidationErrorCodes.TypeUnknown,
                $"{path}.field",
                $"The field '{name}' on the exposed entity '{source.Entity.Physical.Identity}' has an unsupported scalar type and cannot be used."));
        }
    }

    private static void ValidateLimits(CqmQuery query, CqmQueryLimits limits, List<CqmValidationError> errors)
    {
        var structural = limits.Structural;
        if (query.Joins.Count > structural.MaxJoins)
        {
            Limit(errors, "$.joins", $"The query declares {query.Joins.Count} joins, above the maximum of {structural.MaxJoins}.");
        }

        if (query.Select.Count > structural.MaxSelectItems)
        {
            Limit(errors, "$.select", $"The query selects {query.Select.Count} items, above the maximum of {structural.MaxSelectItems}.");
        }

        if (query.GroupBy.Count > structural.MaxGroupByFields)
        {
            Limit(errors, "$.groupBy", $"The query groups by {query.GroupBy.Count} expressions, above the maximum of {structural.MaxGroupByFields}.");
        }

        if (query.OrderBy.Count > structural.MaxOrderByFields)
        {
            Limit(errors, "$.orderBy", $"The query orders by {query.OrderBy.Count} keys, above the maximum of {structural.MaxOrderByFields}.");
        }

        if (query.Page.Limit > structural.MaxPageSize)
        {
            Limit(errors, "$.page.limit", $"The page limit {query.Page.Limit} is above the maximum of {structural.MaxPageSize}.");
        }

        if ((long)query.Page.Offset + query.Page.Limit > limits.MaxRows)
        {
            Limit(errors, "$.page", $"The page offset plus limit exceeds the maximum row budget of {limits.MaxRows}.");
        }

        CheckDepth(null, "$.from", structural.MaxExpressionDepth, errors);
        var depthErrors = errors.Count;
        for (var index = 0; index < query.Joins.Count; index++)
        {
            CheckDepth(query.Joins[index].On, string.Create(CultureInfo.InvariantCulture, $"$.joins[{index}].on"), structural.MaxExpressionDepth, errors);
        }

        for (var index = 0; index < query.Select.Count; index++)
        {
            CheckDepth(query.Select[index].Expression, string.Create(CultureInfo.InvariantCulture, $"$.select[{index}].expression"), structural.MaxExpressionDepth, errors);
        }

        CheckDepth(query.Where, "$.where", structural.MaxExpressionDepth, errors);
        for (var index = 0; index < query.GroupBy.Count; index++)
        {
            CheckDepth(query.GroupBy[index], string.Create(CultureInfo.InvariantCulture, $"$.groupBy[{index}]"), structural.MaxExpressionDepth, errors);
        }

        CheckDepth(query.Having, "$.having", structural.MaxExpressionDepth, errors);
        for (var index = 0; index < query.OrderBy.Count; index++)
        {
            CheckDepth(query.OrderBy[index].Expression, string.Create(CultureInfo.InvariantCulture, $"$.orderBy[{index}].expression"), structural.MaxExpressionDepth, errors);
        }

        // Q3-05: the aggregate cap is only meaningful (and safe to walk) once the depth is within bounds.
        if (errors.Count == depthErrors)
        {
            var aggregates = query.Select.Sum(item => CountAggregates(item.Expression))
                + (query.Having is null ? 0 : CountAggregates(query.Having))
                + query.OrderBy.Sum(item => CountAggregates(item.Expression));
            if (aggregates > structural.MaxAggregates)
            {
                Limit(errors, "$.select", $"The query uses {aggregates} aggregates, above the maximum of {structural.MaxAggregates}.");
            }
        }
    }

    private static int CountAggregates(CqmExpression expression) => expression switch
    {
        CqmOperatorExpression op => op.Arguments.Sum(CountAggregates),
        CqmFunctionExpression function => function.Arguments.Sum(CountAggregates),
        CqmAggregateExpression aggregate => 1 + (aggregate.Expression is null ? 0 : CountAggregates(aggregate.Expression)),
        _ => 0,
    };

    private static void CheckDepth(CqmExpression? expression, string path, int maximum, List<CqmValidationError> errors)
    {
        if (expression is not null && ExpressionDepth(expression) > maximum)
        {
            Limit(errors, path, $"The expression nesting exceeds the maximum of {maximum}.");
        }
    }

    private static int ExpressionDepth(CqmExpression expression) => expression switch
    {
        CqmOperatorExpression op => 1 + op.Arguments.Max(ExpressionDepth),
        CqmFunctionExpression function => 1 + function.Arguments.Max(ExpressionDepth),
        CqmAggregateExpression { Expression: not null } aggregate => 1 + ExpressionDepth(aggregate.Expression),
        _ => 1,
    };

    private static void Limit(List<CqmValidationError> errors, string path, string message) =>
        errors.Add(new CqmValidationError(CqmValidationErrorCodes.LimitExceeded, path, message));
}
