namespace TheSqlODataMcp.Core.Cqm;

/// <summary>Whether a query returns entity rows or an analytical (grouped/aggregated) result.</summary>
public enum QueryClass
{
    Entity,
    Analytical,
}

/// <summary>
/// The outcome of one execution: the compact envelope, or stable-coded errors. Failure messages never
/// contain SQL, connection strings, or literal values.
/// </summary>
public sealed class QueryExecutionResult
{
    private QueryExecutionResult(QueryResultEnvelope? result, IReadOnlyList<CqmValidationError> errors, QueryClass? queryClass)
    {
        Result = result;
        Errors = errors;
        Class = queryClass;
    }

    public bool Succeeded => Result is not null;

    public QueryResultEnvelope? Result { get; }

    public IReadOnlyList<CqmValidationError> Errors { get; }

    /// <summary>The query class when binding and planning succeeded; null when they did not.</summary>
    public QueryClass? Class { get; }

    public static QueryExecutionResult Success(QueryResultEnvelope result, QueryClass queryClass = QueryClass.Entity) =>
        new(result, [], queryClass);

    public static QueryExecutionResult Failure(string code, string message, string path = "$", QueryClass? queryClass = null) =>
        new(null, [new CqmValidationError(code, path, message)], queryClass);

    public static QueryExecutionResult Failure(IReadOnlyList<CqmValidationError> errors, QueryClass? queryClass = null) =>
        new(null, errors, queryClass);
}

/// <summary>The outcome of validating a query without executing it.</summary>
public sealed class QueryValidationResult
{
    private QueryValidationResult(QueryClass? queryClass, IReadOnlyList<QueryResultColumn> columns, IReadOnlyList<CqmValidationError> errors)
    {
        Class = queryClass;
        Columns = columns;
        Errors = errors;
    }

    public bool Succeeded => Errors.Count == 0;

    public QueryClass? Class { get; }

    public IReadOnlyList<QueryResultColumn> Columns { get; }

    public IReadOnlyList<CqmValidationError> Errors { get; }

    public static QueryValidationResult Success(QueryClass queryClass, IReadOnlyList<QueryResultColumn> columns) =>
        new(queryClass, columns, []);

    public static QueryValidationResult Failure(IReadOnlyList<CqmValidationError> errors) => new(null, [], errors);
}

/// <summary>
/// The provider-independent query seam the protocol adapters depend on (Protocols may reference Core only).
/// Execution and validation share one pipeline: bind, plan, compile; validation stops before the source.
/// </summary>
public interface IQueryEngine
{
    Task<QueryExecutionResult> ExecuteAsync(
        CqmQuery query,
        ICatalogSnapshot snapshot,
        CqmQueryLimits? queryLimits = null,
        CancellationToken cancellationToken = default);

    QueryValidationResult Validate(CqmQuery query, ICatalogSnapshot snapshot, CqmQueryLimits? queryLimits = null);
}
