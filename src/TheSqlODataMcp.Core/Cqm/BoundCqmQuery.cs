using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Core.Cqm;

/// <summary>One resolved source: the root entity or a join.</summary>
public sealed class BoundSource
{
    public BoundSource(string alias, MergedEntity entity, string? relationshipName = null)
    {
        Alias = alias;
        Entity = entity;
        RelationshipName = relationshipName;
    }

    public string Alias { get; }

    public MergedEntity Entity { get; }

    /// <summary>The resolved relationship name for a join, or null for the root and explicit-on joins.</summary>
    public string? RelationshipName { get; }
}

/// <summary>One output column and the expression that produces it.</summary>
public sealed class BoundOutputColumn
{
    public BoundOutputColumn(string alias, CqmExpression expression)
    {
        Alias = alias;
        Expression = expression;
    }

    public string Alias { get; }

    public CqmExpression Expression { get; }
}

/// <summary>A query bound to one catalog snapshot; no identifier was taken from request text.</summary>
public sealed class BoundCqmQuery
{
    private readonly IReadOnlyList<BoundSource> sources;
    private readonly IReadOnlyList<BoundOutputColumn> outputColumns;
    private readonly IReadOnlyDictionary<string, MergedEntity> entitiesByAlias;

    internal BoundCqmQuery(
        ICatalogSnapshot snapshot,
        CqmQuery query,
        IReadOnlyList<BoundSource> sources,
        IReadOnlyList<BoundOutputColumn> outputColumns)
    {
        Snapshot = snapshot;
        Query = query;
        this.sources = sources;
        this.outputColumns = outputColumns;
        entitiesByAlias = sources.ToDictionary(static source => source.Alias, static source => source.Entity, StringComparer.Ordinal);
    }

    public ICatalogSnapshot Snapshot { get; }

    public long RevisionId => Snapshot.RevisionId;

    public CqmQuery Query { get; }

    /// <summary>The root source first, then joins in query order.</summary>
    public IReadOnlyList<BoundSource> Sources => sources;

    public IReadOnlyList<BoundOutputColumn> OutputColumns => outputColumns;

    public MergedEntity? FindEntity(string alias) => entitiesByAlias.GetValueOrDefault(alias);
}

/// <summary>The outcome of <see cref="CqmBinder.Bind"/>: a bound query or every detectable error in one pass.</summary>
public sealed class CqmBindResult
{
    private CqmBindResult(BoundCqmQuery? query, IReadOnlyList<CqmValidationError> errors)
    {
        Query = query;
        Errors = errors;
    }

    public bool Succeeded => Query is not null;

    public BoundCqmQuery? Query { get; }

    public IReadOnlyList<CqmValidationError> Errors { get; }

    public static CqmBindResult Success(BoundCqmQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return new CqmBindResult(query, []);
    }

    public static CqmBindResult Failure(IReadOnlyList<CqmValidationError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("A failed bind result requires at least one error.", nameof(errors));
        }

        return new CqmBindResult(null, errors);
    }
}
