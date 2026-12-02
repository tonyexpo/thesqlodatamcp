using System.Collections.ObjectModel;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.SqlServer;

/// <summary>
/// Discovery and exposure options for <see cref="SqlServerCatalogIntrospector"/>. Construction is the startup
/// validation point: a missing or empty schema list fails instead of silently exposing <c>dbo</c>, and every
/// exclusion must be a well-formed <c>schema.object</c> reference.
/// </summary>
public sealed class SqlServerCatalogIntrospectionOptions
{
    public const int MaxIncludedSchemas = 100;
    public const int MaxExcludedObjects = 1_000;
    private const int MaxIdentifierLength = 128;

    public SqlServerCatalogIntrospectionOptions(
        IEnumerable<string> includedSchemas,
        IEnumerable<string>? excludedObjects = null,
        int commandTimeoutSeconds = 30)
    {
        ArgumentNullException.ThrowIfNull(includedSchemas, nameof(includedSchemas));
        if (commandTimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(commandTimeoutSeconds), "The command timeout must be positive.");
        }

        IncludedSchemas = CopyDistinct(
            includedSchemas,
            "IncludedSchemas",
            MaxIncludedSchemas,
            requireAtLeastOne: true,
            static value => RequireIdentifier(value, "IncludedSchemas"));
        ExcludedObjects = CopyDistinct(
            excludedObjects ?? [],
            "ExcludedObjects",
            MaxExcludedObjects,
            requireAtLeastOne: false,
            static value => ParseObjectReference(value));
        CommandTimeoutSeconds = commandTimeoutSeconds;
    }

    /// <summary>The non-system schemas discovery is allowed to see. Never empty.</summary>
    public IReadOnlyList<string> IncludedSchemas { get; }

    /// <summary>Individual table/view objects that are hidden even when their schema is included.</summary>
    public IReadOnlyList<PhysicalObjectIdentity> ExcludedObjects { get; }

    public int CommandTimeoutSeconds { get; }

    private static ReadOnlyCollection<T> CopyDistinct<T>(
        IEnumerable<string> values,
        string parameterName,
        int maximum,
        bool requireAtLeastOne,
        Func<string, T> selector)
    {
        var copy = new List<T>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in values)
        {
            if (copy.Count >= maximum)
            {
                throw new ArgumentException($"{parameterName} cannot contain more than {maximum} entries.", parameterName);
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
            var selected = selector(value);
            var key = value;
            if (!seen.Add(key))
            {
                throw new ArgumentException($"{parameterName} cannot contain duplicate entries.", parameterName);
            }

            copy.Add(selected);
        }

        if (requireAtLeastOne && copy.Count == 0)
        {
            throw new ArgumentException($"{parameterName} must contain at least one entry.", parameterName);
        }

        return copy.AsReadOnly();
    }

    private static string RequireIdentifier(string value, string parameterName)
    {
        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ArgumentException($"{parameterName} entries cannot have leading or trailing whitespace.", parameterName);
        }

        if (value.Length > MaxIdentifierLength)
        {
            throw new ArgumentException($"{parameterName} entries cannot exceed {MaxIdentifierLength} characters.", parameterName);
        }

        return value;
    }

    private static PhysicalObjectIdentity ParseObjectReference(string value)
    {
        RequireIdentifier(value, "ExcludedObjects");
        var separator = value.IndexOf('.', StringComparison.Ordinal);
        if (separator <= 0 || separator == value.Length - 1 || value.IndexOf('.', separator + 1) >= 0)
        {
            throw new ArgumentException(
                "ExcludedObjects entries must be schema.object references and cannot contain more than one dot.",
                nameof(value));
        }

        return new PhysicalObjectIdentity(value[..separator], value[(separator + 1)..]);
    }
}
