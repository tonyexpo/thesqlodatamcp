using System.Data.Common;
using Microsoft.Data.SqlClient;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.SqlServer;

/// <summary>
/// SQL Server implementation of <see cref="ITechnicalCatalogSource"/>. It is a thin adapter over
/// <see cref="SqlServerCatalogIntrospector"/> whose only job is to translate transport/availability
/// failures into the provider-independent <see cref="CatalogSourceUnavailableException"/> the host
/// lifecycle understands.
/// </summary>
public sealed class SqlServerTechnicalCatalogSource : ITechnicalCatalogSource
{
    private readonly SqlServerCatalogIntrospector introspector;

    public SqlServerTechnicalCatalogSource(string connectionString, SqlServerCatalogIntrospectionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        introspector = new SqlServerCatalogIntrospector(connectionString, options);
    }

    public async Task<TechnicalCatalog> IntrospectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return await introspector.IntrospectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsUnavailable(exception))
        {
            // Never include the connection string: the provider message may name the server/database but
            // must not carry credentials, and the host logs only the exception type at warning level.
            var (code, permanent) = Classify(exception);
            throw new CatalogSourceUnavailableException(
                "The SQL Server source could not be introspected. See the inner exception for the provider detail.",
                exception,
                code,
                permanent);
        }
    }

    /// <summary>
    /// Separates failures an operator must fix (the identity is rejected or lacks a permission) from transient
    /// connectivity, walking the whole exception chain for provider error numbers.
    /// </summary>
    internal static (string Code, bool Permanent) Classify(Exception exception)
    {
        var numbers = new List<int>();
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql)
            {
                foreach (SqlError error in sql.Errors)
                {
                    numbers.Add(error.Number);
                }
            }
        }

        return SqlServerSourceErrors.Classify(numbers);
    }

    private static bool IsUnavailable(Exception exception) => exception switch
    {
        SqlException => true,
        DbException => true,
        TimeoutException => true,
        IOException => true,
        InvalidOperationException => true,
        _ => false,
    };
}
