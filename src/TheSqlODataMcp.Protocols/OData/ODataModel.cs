using System.Globalization;
using Microsoft.OData.Edm;
using TheSqlODataMcp.Core.Catalog;
using TheSqlODataMcp.Core.Cqm;

namespace TheSqlODataMcp.Protocols.OData;

/// <summary>One property of an exposed OData entity type and the catalog field behind it.</summary>
public sealed class ODataModelProperty
{
    internal ODataModelProperty(string name, string field, CanonicalScalarType type, bool isNullable, bool isKey)
    {
        Name = name;
        Field = field;
        Type = type;
        IsNullable = isNullable;
        IsKey = isKey;
    }

    /// <summary>The EDM property name (a valid OData simple identifier).</summary>
    public string Name { get; }

    /// <summary>The physical field name used in CQM field references.</summary>
    public string Field { get; }

    public CanonicalScalarType Type { get; }

    public bool IsNullable { get; }

    public bool IsKey { get; }
}

/// <summary>One exposed OData entity set: its names, the catalog entity and its properties in field order.</summary>
public sealed class ODataEntitySet
{
    internal ODataEntitySet(string name, string typeName, MergedEntity entity, IReadOnlyList<ODataModelProperty> properties)
    {
        Name = name;
        TypeName = typeName;
        Entity = entity;
        Properties = properties;
        Key = properties.Where(static property => property.IsKey).ToArray();
        Identity = entity.Physical.Identity.ToString();
    }

    public string Name { get; }

    public string TypeName { get; }

    /// <summary>The <c>schema.object</c> reference used as the CQM <c>from.entity</c>.</summary>
    public string Identity { get; }

    public MergedEntity Entity { get; }

    public IReadOnlyList<ODataModelProperty> Properties { get; }

    /// <summary>The key properties in declared key order.</summary>
    public IReadOnlyList<ODataModelProperty> Key { get; }
}

/// <summary>An entity or field that could not be projected into OData, with a stable reason code. Never a hidden object.</summary>
public sealed record ODataSkipped(string Entity, string? Field, string Reason);

/// <summary>
/// The runtime EDM for one catalog revision (handoff §13, ADR 0026): built only from the <see cref="CatalogReadView"/>, so
/// hidden objects are absent by construction. Immutable and shared across requests.
/// </summary>
public sealed class ODataModel
{
    public const string Namespace = "Gateway";
    public const string ContainerName = "Container";

    internal ODataModel(
        long revisionId,
        IEdmModel edm,
        IReadOnlyList<ODataEntitySet> sets,
        IReadOnlyList<ODataSkipped> skipped)
    {
        RevisionId = revisionId;
        Edm = edm;
        Sets = sets;
        Skipped = skipped;
        ByName = sets.ToDictionary(static set => set.Name, StringComparer.Ordinal);
    }

    public long RevisionId { get; }

    public IEdmModel Edm { get; }

    public IReadOnlyList<ODataEntitySet> Sets { get; }

    public IReadOnlyList<ODataSkipped> Skipped { get; }

    public IReadOnlyDictionary<string, ODataEntitySet> ByName { get; }

    public ODataEntitySet? Find(string name) => ByName.GetValueOrDefault(name);
}

/// <summary>Skip reasons reported for objects that stay outside the OData surface.</summary>
public static class ODataSkipReasons
{
    public const string Disabled = "odata.disabled";
    public const string NoKey = "odata.noKey";
    public const string KeyNullable = "odata.keyNullable";
    public const string KeyUnsupportedType = "odata.keyUnsupportedType";
    public const string NameInvalid = "odata.nameInvalid";
    public const string NameDuplicate = "odata.nameDuplicate";
    public const string TypeUnsupported = "odata.typeUnsupported";
    public const string NoProperties = "odata.noProperties";
}

/// <summary>Deterministic EDM identifier rules shared by the model and the tests.</summary>
public static class ODataNaming
{
    public const int MaxIdentifierLength = 128;

    /// <summary>Whether <paramref name="value"/> is a usable EDM simple identifier (letters, digits, underscore; not leading digit).</summary>
    public static bool IsValidIdentifier(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxIdentifierLength)
        {
            return false;
        }

        if (!(char.IsLetter(value[0]) || value[0] == '_'))
        {
            return false;
        }

        foreach (var character in value)
        {
            if (!(char.IsLetterOrDigit(character) || character == '_'))
            {
                return false;
            }
        }

        return !value.Any(char.IsSurrogate);
    }

    /// <summary>
    /// Replaces every character outside letters, digits and underscore by <c>_</c>, prefixes a leading digit and truncates;
    /// the result is always a valid identifier.
    /// </summary>
    public static string Sanitize(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var buffer = new System.Text.StringBuilder(Math.Min(value.Length + 1, MaxIdentifierLength));
        foreach (var character in value)
        {
            buffer.Append(char.IsLetterOrDigit(character) && !char.IsSurrogate(character) ? character : '_');
        }

        if (buffer.Length == 0 || char.IsDigit(buffer[0]))
        {
            buffer.Insert(0, '_');
        }

        if (buffer.Length > MaxIdentifierLength)
        {
            buffer.Length = MaxIdentifierLength;
        }

        return buffer.ToString();
    }

    internal static string Unique(string preferred, ISet<string> used, int ordinal)
    {
        if (used.Add(preferred))
        {
            return preferred;
        }

        var suffix = "_" + ordinal.ToString(CultureInfo.InvariantCulture);
        var candidate = (preferred.Length + suffix.Length > MaxIdentifierLength ? preferred[..(MaxIdentifierLength - suffix.Length)] : preferred) + suffix;
        var counter = ordinal;
        while (!used.Add(candidate))
        {
            counter++;
            suffix = "_" + counter.ToString(CultureInfo.InvariantCulture);
            candidate = (preferred.Length + suffix.Length > MaxIdentifierLength ? preferred[..(MaxIdentifierLength - suffix.Length)] : preferred) + suffix;
        }

        return candidate;
    }
}

/// <summary>Builds the <see cref="ODataModel"/> for a catalog snapshot.</summary>
public static class ODataModelBuilder
{
    public static ODataModel Build(ICatalogSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var skipped = new List<ODataSkipped>();
        var setNames = new HashSet<string>(StringComparer.Ordinal);
        var typeNames = new HashSet<string>(StringComparer.Ordinal);
        var sets = new List<ODataEntitySet>();

        foreach (var entity in snapshot.View.Catalog.Entities.OrderBy(static entity => entity.Physical.Identity.ToString(), StringComparer.Ordinal))
        {
            var identity = entity.Physical.Identity.ToString();
            if (entity.OData?.Enabled == false)
            {
                skipped.Add(new ODataSkipped(identity, null, ODataSkipReasons.Disabled));
                continue;
            }

            if (entity.EffectiveKeyFields.Count == 0)
            {
                skipped.Add(new ODataSkipped(identity, null, ODataSkipReasons.NoKey));
                continue;
            }

            var fieldsByName = entity.Fields.ToDictionary(static field => field.Physical.Name, StringComparer.Ordinal);
            var keyProblem = KeyProblem(entity, fieldsByName);
            if (keyProblem is not null)
            {
                skipped.Add(new ODataSkipped(identity, null, keyProblem));
                continue;
            }

            string setName;
            if (entity.OData?.EntitySetName is { } configured)
            {
                if (!ODataNaming.IsValidIdentifier(configured))
                {
                    skipped.Add(new ODataSkipped(identity, null, ODataSkipReasons.NameInvalid));
                    continue;
                }

                if (!setNames.Add(configured))
                {
                    skipped.Add(new ODataSkipped(identity, null, ODataSkipReasons.NameDuplicate));
                    continue;
                }

                setName = configured;
            }
            else
            {
                setName = ODataNaming.Unique(ODataNaming.Sanitize(identity.Replace('.', '_')), setNames, sets.Count + 1);
            }

            var typeName = ODataNaming.Unique(setName + "Type", typeNames, sets.Count + 1);

            var keyFields = entity.EffectiveKeyFields.ToHashSet(StringComparer.Ordinal);
            var propertyNames = new HashSet<string>(StringComparer.Ordinal);
            var properties = new List<ODataModelProperty>();
            var ordered = entity.Fields.OrderBy(static field => field.Physical.Ordinal).ToArray();
            // Keys first so a collision never renames a key property.
            var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var field in ordered.Where(field => keyFields.Contains(field.Physical.Name)).Concat(ordered.Where(field => !keyFields.Contains(field.Physical.Name))))
            {
                if (field.Physical.CanonicalType == CanonicalScalarType.Unknown)
                {
                    skipped.Add(new ODataSkipped(identity, field.Physical.Name, ODataSkipReasons.TypeUnsupported));
                    continue;
                }

                var preferred = ODataNaming.IsValidIdentifier(field.Physical.Name) ? field.Physical.Name : ODataNaming.Sanitize(field.Physical.Name);
                resolved[field.Physical.Name] = ODataNaming.Unique(preferred, propertyNames, field.Physical.Ordinal);
            }

            foreach (var field in ordered)
            {
                if (resolved.TryGetValue(field.Physical.Name, out var propertyName))
                {
                    properties.Add(new ODataModelProperty(
                        propertyName,
                        field.Physical.Name,
                        field.Physical.CanonicalType,
                        field.Physical.IsNullable && !keyFields.Contains(field.Physical.Name),
                        keyFields.Contains(field.Physical.Name)));
                }
            }

            if (properties.Count == 0)
            {
                skipped.Add(new ODataSkipped(identity, null, ODataSkipReasons.NoProperties));
                setNames.Remove(setName);
                continue;
            }

            // Preserve the declared key order for composite keys.
            var keyOrder = entity.EffectiveKeyFields.Select(key => resolved[key]).ToArray();
            var keyed = properties.Where(static property => property.IsKey).OrderBy(property => Array.IndexOf(keyOrder, property.Name)).ToArray();
            var ordinary = properties.Where(static property => !property.IsKey);
            var all = keyed.Concat(ordinary).ToArray();
            sets.Add(new ODataEntitySet(setName, typeName, entity, all));
        }

        return new ODataModel(snapshot.RevisionId, BuildEdm(sets), sets, skipped);
    }

    private static string? KeyProblem(MergedEntity entity, Dictionary<string, MergedField> fieldsByName)
    {
        foreach (var key in entity.EffectiveKeyFields)
        {
            if (!fieldsByName.TryGetValue(key, out var field))
            {
                return ODataSkipReasons.NoKey;
            }

            if (field.Physical.IsNullable)
            {
                return ODataSkipReasons.KeyNullable;
            }

            if (field.Physical.CanonicalType is CanonicalScalarType.Unknown or CanonicalScalarType.Json or CanonicalScalarType.Binary or CanonicalScalarType.Double)
            {
                return ODataSkipReasons.KeyUnsupportedType;
            }
        }

        return null;
    }

    private static EdmModel BuildEdm(IReadOnlyList<ODataEntitySet> sets)
    {
        var model = new EdmModel();
        var container = new EdmEntityContainer(ODataModel.Namespace, ODataModel.ContainerName);
        model.AddElement(container);

        foreach (var set in sets)
        {
            var type = new EdmEntityType(ODataModel.Namespace, set.TypeName);
            var created = new Dictionary<string, EdmStructuralProperty>(StringComparer.Ordinal);
            foreach (var property in set.Properties)
            {
                created[property.Name] = type.AddStructuralProperty(property.Name, ToEdmType(property, set.Entity));
            }

            type.AddKeys(set.Key.Select(property => created[property.Name]));
            model.AddElement(type);
            container.AddEntitySet(set.Name, type);
        }

        return model;
    }

    private static IEdmTypeReference ToEdmType(ODataModelProperty property, MergedEntity entity)
    {
        var nullable = property.IsNullable;
        var core = EdmCoreModel.Instance;
        var details = entity.Fields.First(field => field.Physical.Name == property.Field).Physical.ProviderType;
        return property.Type switch
        {
            CanonicalScalarType.Boolean => core.GetBoolean(nullable),
            CanonicalScalarType.Int16 => core.GetInt16(nullable),
            CanonicalScalarType.Int32 => core.GetInt32(nullable),
            CanonicalScalarType.Int64 => core.GetInt64(nullable),
            CanonicalScalarType.Decimal => details.Precision is > 0 and <= 38
                ? core.GetDecimal(details.Precision, details.Scale ?? 0, nullable)
                : core.GetDecimal(null, null, nullable),
            CanonicalScalarType.Double => core.GetDouble(nullable),
            CanonicalScalarType.Guid => core.GetGuid(nullable),
            CanonicalScalarType.Date => core.GetDate(nullable),
            CanonicalScalarType.Time => core.GetTimeOfDay(nullable),
            CanonicalScalarType.DateTime or CanonicalScalarType.DateTimeOffset => core.GetDateTimeOffset(nullable),
            CanonicalScalarType.Binary => core.GetBinary(nullable),
            _ => core.GetString(nullable),
        };
    }
}
