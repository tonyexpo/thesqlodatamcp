using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Core.Cqm;

/// <summary>A canonical scalar type plus nullability, as inferred for one expression.</summary>
public sealed record CqmType(CanonicalScalarType Scalar, bool IsNullable)
{
    public static CqmType Boolean(bool isNullable = false) => new(CanonicalScalarType.Boolean, isNullable);

    public static CqmType Integer32(bool isNullable = false) => new(CanonicalScalarType.Int32, isNullable);

    public static CqmType Integer64(bool isNullable = false) => new(CanonicalScalarType.Int64, isNullable);

    public bool IsNumeric => Scalar is CanonicalScalarType.Int16 or CanonicalScalarType.Int32
        or CanonicalScalarType.Int64 or CanonicalScalarType.Decimal or CanonicalScalarType.Double;

    public bool IsTemporal => Scalar is CanonicalScalarType.Date or CanonicalScalarType.Time
        or CanonicalScalarType.DateTime or CanonicalScalarType.DateTimeOffset;

    public bool IsInteger => Scalar is CanonicalScalarType.Int16 or CanonicalScalarType.Int32 or CanonicalScalarType.Int64;

    public CqmType WithNullable(bool isNullable) => this with { IsNullable = IsNullable || isNullable };
}

/// <summary>The stable wire names of the canonical scalar types, shared by every adapter and the CQM JSON contract.</summary>
public static class CanonicalScalarTypeNames
{
    public static string ToWireName(CanonicalScalarType value) => CanonicalScalarTypeJsonConverter.ToWireName(value);
}
