using System.Text;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.SqlServer;

public sealed class SqlServerExecutionOptions
{
    public int TimeoutSeconds { get; init; } = 60;

    public int MaxResultBytes { get; init; } = 10 * 1024 * 1024;

    public int MaxConcurrentQueries { get; init; } = 8;

    public int MaxRows { get; init; } = 10_000;

    /// <summary>How long a request may wait for a free execution permit before it is rejected as busy.</summary>
    public int AdmissionWaitSeconds { get; init; } = 10;

    /// <summary>
    /// The most requests allowed to wait for a permit at once. Beyond it a request is refused as busy immediately, so a burst
    /// cannot park an unbounded number of tasks and connections-to-be behind the semaphore.
    /// </summary>
    public int MaxQueuedQueries { get; init; } = 64;
}

/// <summary>
/// Binds, plans, compiles, and executes one CQM query against SQL Server through a read-only ADO.NET
/// connection. The permit is always released, cancellation and timeout are propagated, result bytes are
/// bounded while reading, and failure messages never contain SQL, connection strings, or literal values.
/// </summary>
public sealed class SqlServerQueryExecutor : IQueryEngine, IDisposable, IAsyncDisposable
{
    private readonly string connectionString;
    private readonly SqlServerExecutionOptions options;
    private readonly QueryAdmission admission;

    public SqlServerQueryExecutor(string connectionString, SqlServerExecutionOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(options);
        if (options.TimeoutSeconds <= 0 || options.MaxResultBytes <= 0 || options.MaxConcurrentQueries <= 0 || options.MaxRows <= 0 || options.AdmissionWaitSeconds <= 0 || options.MaxQueuedQueries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Execution limits must be positive.");
        }

        this.connectionString = connectionString;
        this.options = options;
        admission = new QueryAdmission(options.MaxConcurrentQueries, options.MaxQueuedQueries, TimeSpan.FromSeconds(options.AdmissionWaitSeconds));
    }

    public void Dispose() => admission.Dispose();

    public ValueTask DisposeAsync()
    {
        admission.Dispose();
        return ValueTask.CompletedTask;
    }

    public async Task<QueryExecutionResult> ExecuteAsync(
        CqmQuery query,
        ICatalogSnapshot snapshot,
        CqmQueryLimits? queryLimits = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(snapshot);

        var prepared = Prepare(query, snapshot, queryLimits);
        if (prepared.Errors.Count > 0)
        {
            return QueryExecutionResult.Failure(prepared.Errors, prepared.Class);
        }

        var plan = prepared.Plan!;
        var compiled = prepared.Compiled!;
        var queryClass = prepared.Class!.Value;

        switch (await admission.AcquireAsync(cancellationToken).ConfigureAwait(false))
        {
            case AdmissionOutcome.Busy:
                return QueryExecutionResult.Failure("execution.busy", "The gateway is at its concurrent query limit; retry shortly.");
            case AdmissionOutcome.Cancelled:
                return QueryExecutionResult.Failure("execution.cancelled", "The query was cancelled.");
        }

        try
        {
            // One overall deadline for connect + count + read, in addition to the per-command timeout, which restarts on every read.
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
            try
            {
                return await ExecuteCompiledAsync(query, snapshot, plan, compiled, queryClass, deadline.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                return QueryExecutionResult.Failure("execution.timeout", "The query timed out.");
            }
            catch (SqlException) when (!cancellationToken.IsCancellationRequested && deadline.IsCancellationRequested)
            {
                // The overall deadline cancelled an in-flight command and SqlClient reported it as a SqlException.
                return QueryExecutionResult.Failure("execution.timeout", "The query timed out.");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return QueryExecutionResult.Failure("execution.cancelled", "The query was cancelled.");
        }
        catch (SqlException ex) when (ex.Number == -2)
        {
            return QueryExecutionResult.Failure("execution.timeout", "The query timed out.");
        }
        catch (SqlException) when (cancellationToken.IsCancellationRequested)
        {
            // SqlClient may surface a cancelled in-flight command as "Operation cancelled by user" instead of OperationCanceledException.
            return QueryExecutionResult.Failure("execution.cancelled", "The query was cancelled.");
        }
        catch (SourceUnavailableException)
        {
            return QueryExecutionResult.Failure("execution.sourceUnavailable", "The reporting source is unavailable.");
        }
        catch (SqlException ex) when (ex.Number is 2 or 53 or 4060 or 18456 or -1 or 10060 or 10061 or 11001 or 40613)
        {
            return QueryExecutionResult.Failure("execution.sourceUnavailable", "The reporting source is unavailable.");
        }
        catch (SqlException ex) when (IsSchemaDrift(ex.Number))
        {
            // The source no longer matches the catalog the query was planned against (renamed or dropped object or column).
            // Value-driven errors (conversion, overflow, divide by zero) are not drift and stay execution.failed.
            return QueryExecutionResult.Failure("execution.sourceSchemaChanged", "The reporting source no longer matches the active catalog; an administrator must refresh it.");
        }
        catch (SqlException)
        {
            return QueryExecutionResult.Failure("execution.failed", "The query could not be executed.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or InvalidCastException or OverflowException)
        {
            return QueryExecutionResult.Failure("execution.failed", "The query could not be executed.");
        }
        finally
        {
            admission.Release();
        }
    }

    /// <summary>Binds, plans and compiles without touching the source. Shared by execution and validation.</summary>
    public QueryValidationResult Validate(CqmQuery query, ICatalogSnapshot snapshot, CqmQueryLimits? queryLimits = null)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(snapshot);
        var prepared = Prepare(query, snapshot, queryLimits);
        return prepared.Errors.Count > 0
            ? QueryValidationResult.Failure(prepared.Errors)
            : QueryValidationResult.Success(
                prepared.Class!.Value,
                prepared.Plan!.Columns.Select(column => new QueryResultColumn(column.Alias, column.Type.Scalar)).ToArray());
    }

    private static Prepared Prepare(CqmQuery query, ICatalogSnapshot snapshot, CqmQueryLimits? queryLimits)
    {
        var bind = CqmBinder.Bind(query, snapshot, queryLimits);
        if (!bind.Succeeded)
        {
            return new Prepared(null, null, null, bind.Errors);
        }

        var plan = CqmQueryPlanner.Plan(bind.Query!);
        if (!plan.Succeeded)
        {
            return new Prepared(null, null, null, plan.Errors);
        }

        var queryClass = plan.Plan!.IsAnalytical ? QueryClass.Analytical : QueryClass.Entity;
        try
        {
            return new Prepared(plan.Plan, SqlServerQueryCompiler.Compile(plan.Plan), queryClass, []);
        }
        catch (SqlServerCompilationException ex)
        {
            return new Prepared(null, null, queryClass, [new CqmValidationError(ex.Code, "$", ex.Message)]);
        }
    }

    /// <summary>
    /// SQL Server errors that mean a referenced object or column no longer exists (invalid column name, ambiguous column,
    /// invalid object name, multi-part identifier could not be bound). Value-driven errors are never drift.
    /// </summary>
    internal static bool IsSchemaDrift(int number) => number is 206 or 207 or 208 or 4104 or 4121;

    private sealed record Prepared(CqmPlan? Plan, CompiledQuery? Compiled, QueryClass? Class, IReadOnlyList<CqmValidationError> Errors);

    private async Task<QueryExecutionResult> ExecuteCompiledAsync(
        CqmQuery query,
        ICatalogSnapshot snapshot,
        CqmPlan plan,
        CompiledQuery compiled,
        QueryClass queryClass,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        await using var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException ex)
        {
            throw new SourceUnavailableException(ex);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = compiled.Sql;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = options.TimeoutSeconds;
        AddParameters(command, compiled.Parameters);

        long? totalCount = null;
        if (compiled.CountSql is not null)
        {
            await using var countCommand = connection.CreateCommand();
            countCommand.CommandText = compiled.CountSql;
            countCommand.CommandType = CommandType.Text;
            countCommand.CommandTimeout = options.TimeoutSeconds;
            AddParameters(countCommand, compiled.Parameters);
            totalCount = Convert.ToInt64(await countCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
        }

        var rows = new List<IReadOnlyList<object?>>();
        var truncated = false;
        var bytes = 0L;
        await using (var reader = await command.ExecuteReaderAsync(CommandBehavior.SequentialAccess, cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (rows.Count >= options.MaxRows || rows.Count >= query.Page.Limit)
                {
                    truncated = true;
                    break;
                }

                var row = new object?[plan.Columns.Count];
                var overBudget = false;
                for (var index = 0; index < plan.Columns.Count; index++)
                {
                    var scalar = plan.Columns[index].Type.Scalar;
                    if (await reader.IsDBNullAsync(index, cancellationToken).ConfigureAwait(false))
                    {
                        row[index] = null;
                        bytes += 4;
                    }
                    else if (scalar is CanonicalScalarType.String or CanonicalScalarType.Json)
                    {
                        var read = ReadBoundedString(reader, index, options.MaxResultBytes - bytes, out overBudget);
                        row[index] = read;
                        bytes += EstimateBytes(read);
                    }
                    else if (scalar == CanonicalScalarType.Binary)
                    {
                        var read = ReadBoundedBytes(reader, index, options.MaxResultBytes - bytes, out overBudget);
                        row[index] = read;
                        bytes += EstimateBytes(read);
                    }
                    else
                    {
                        var value = ReadValue(reader.GetValue(index), scalar);
                        row[index] = value;
                        bytes += EstimateBytes(value);
                    }

                    // Every column counts against the budget, not only strings and binaries: a wide numeric result is bounded too.
                    if (overBudget || bytes > options.MaxResultBytes)
                    {
                        overBudget = true;
                        truncated = true;
                        break;
                    }
                }

                if (overBudget)
                {
                    break;
                }

                rows.Add(row);
            }

            if (truncated)
            {
                // Disposing a reader that stopped early drains the rest of the result set; cancel the command instead.
                command.Cancel();
            }
        }

        stopwatch.Stop();
        if (truncated && rows.Count == 0)
        {
            return QueryExecutionResult.Failure(
                "execution.resultTooLarge",
                "A single result row exceeds the configured MaxResultBytes budget.");
        }

        var nextOffset = truncated || rows.Count == query.Page.Limit ? query.Page.Offset + rows.Count : (int?)null;
        var envelope = new QueryResultEnvelope(
            plan.Columns.Select(column => new QueryResultColumn(column.Alias, column.Type.Scalar)).ToArray(),
            rows,
            new QueryResultPage(query.Page.Limit, query.Page.Offset, nextOffset, truncated),
            new QueryResultMetadata(stopwatch.ElapsedMilliseconds, PlanCatalogVersion(plan), totalCount),
            truncated ? ["result.truncated"] : []);
        return QueryExecutionResult.Success(envelope, queryClass);
    }

    private static string PlanCatalogVersion(CqmPlan plan) => plan.Bound.Snapshot.View.Catalog.CatalogVersion;

    private static void AddParameters(SqlCommand command, IReadOnlyList<SqlServerParameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            var sqlParameter = command.Parameters.Add(parameter.Name, parameter.Type);
            if (parameter.Size > 0)
            {
                sqlParameter.Size = parameter.Size;
            }

            if (parameter.Precision > 0)
            {
                sqlParameter.Precision = parameter.Precision;
                sqlParameter.Scale = parameter.Scale;
            }

            sqlParameter.Value = parameter.Value ?? DBNull.Value;
        }
    }

    private static string ReadBoundedString(SqlDataReader reader, int index, long remainingBytes, out bool overBudget)
    {
        overBudget = false;
        var builder = new StringBuilder();
        var bufferSize = (int)Math.Clamp(remainingBytes + 1, 1, 8192);
        var buffer = new char[bufferSize];
        long offset = 0;
        while (true)
        {
            var read = reader.GetChars(index, offset, buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            offset += read;
            if ((offset * 2L) > remainingBytes)
            {
                overBudget = true;
                break;
            }

            builder.Append(buffer, 0, (int)read);
        }

        return builder.ToString();
    }

    private static byte[] ReadBoundedBytes(SqlDataReader reader, int index, long remainingBytes, out bool overBudget)
    {
        overBudget = false;
        using var stream = new MemoryStream();
        var bufferSize = (int)Math.Clamp(remainingBytes + 1, 1, 8192);
        var buffer = new byte[bufferSize];
        long offset = 0;
        while (true)
        {
            var read = reader.GetBytes(index, offset, buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            offset += read;
            if (offset > remainingBytes)
            {
                overBudget = true;
                break;
            }

            stream.Write(buffer, 0, (int)read);
        }

        return stream.ToArray();
    }

    private static object? ReadValue(object value, CanonicalScalarType type) => type switch
    {
        CanonicalScalarType.Binary => value is byte[] bytes ? bytes : Convert.FromBase64String(Convert.ToString(value, CultureInfo.InvariantCulture)!),
        CanonicalScalarType.Guid => value is Guid guid ? guid : Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!),
        CanonicalScalarType.DateTime => value is DateTime dateTime ? dateTime : DateTime.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        CanonicalScalarType.DateTimeOffset => value is DateTimeOffset offset ? offset : DateTimeOffset.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        CanonicalScalarType.Date => value is DateTime date ? date.Date : DateTime.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture).Date,
        CanonicalScalarType.Time => value is TimeSpan time ? time : TimeSpan.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture),
        CanonicalScalarType.Json => value is string json ? json : Convert.ToString(value, CultureInfo.InvariantCulture),
        _ => value,
    };

    private static long EstimateBytes(object? value) => value switch
    {
        null => 4,
        string text => 8 + (text.Length * 2L),
        byte[] bytes => 8 + bytes.Length,
        _ => 16,
    };

    private sealed class SourceUnavailableException(Exception inner) : Exception("The reporting source is unavailable.", inner)
    {
    }
}
