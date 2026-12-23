using System.Globalization;
using System.Text.Json.Nodes;
using Json.Schema;
using TheSqlODataMcp.Core.Cqm;
using Markdig;
using Markdig.Extensions.Yaml;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace TheSqlODataMcp.Core.Catalog;

/// <summary>
/// Imports and validates an administrator-authored semantic catalog overlay (Markdown narrative plus
/// YAML metadata, per the v1 schema) against a previously discovered <see cref="TechnicalCatalog"/>.
/// </summary>
/// <remarks>
/// Two independent strictness controls are required together and both run on every import:
/// strict typed YAML deserialization (rejects unrecognized keys, including the six forbidden
/// top-level sections) and versioned JSON Schema evaluation (catches structural/cross-field rules
/// that typed deserialization alone cannot express, such as required fields and enum values).
/// Neither stage stops the other from running, and physical-reference validation against the
/// supplied <see cref="TechnicalCatalog"/> runs whenever a typed document is available, so a single
/// import call collects every independently detectable problem rather than the first one found.
/// This class only imports and validates the overlay in isolation; it does not merge it into a
/// <see cref="TechnicalCatalog"/>.
/// </remarks>
public static class SemanticOverlayImporter
{
    private const int MaxYamlCharacters = 1_000_000;
    private const int MaxMarkdownCharacters = 2_000_000;
    private const int MaxYamlDepth = 64;
    private const int MaxYamlNodes = 100_000;

    private static readonly MarkdownPipeline FrontMatterPipeline = new MarkdownPipelineBuilder().UseYamlFrontMatter().Build();

    private static readonly IDeserializer StrictDeserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    private static readonly JsonSchema Schema = LoadSchema();

    // JsonSchema.Net's Evaluate is not safe to call concurrently on a shared JsonSchema instance for this
    // schema (observed under stress: a $ref-heavy schema evaluated from many threads intermittently
    // returns IsValid=true / omits Details for an actually-invalid document -- a validation bypass, not
    // just a flaky test). Serializing evaluation is cheap relative to catalog-overlay import frequency
    // (an administrative operation, not a query hot path) and eliminates the race by construction.
    private static readonly object SchemaEvaluationLock = new();

    /// <summary>
    /// Imports an overlay expressed as a single Markdown document whose leading YAML front matter
    /// block carries the overlay metadata; the remaining Markdown body is the opaque narrative.
    /// </summary>
    public static SemanticOverlayImportResult ImportMarkdownWithFrontMatter(string markdownWithFrontMatter, TechnicalCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(markdownWithFrontMatter);
        ArgumentNullException.ThrowIfNull(catalog);

        // SQL-A4: Markdig parses the whole document before the front matter is separated, so the
        // combined YAML+Markdown bound must be applied first. A 3.9 MB nested list otherwise reached
        // Markdig despite MaxMarkdownCharacters = 2,000,000 (QA TS4-04).
        if (markdownWithFrontMatter.Length > MaxYamlCharacters + MaxMarkdownCharacters)
        {
            return SemanticOverlayImportResult.Failure(
            [
                new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.MarkdownTooLarge,
                    "$",
                    $"The Markdown document is {markdownWithFrontMatter.Length:N0} characters, above the combined limit of {MaxYamlCharacters + MaxMarkdownCharacters:N0}."),
            ]);
        }

        Markdig.Syntax.MarkdownDocument document;
        try
        {
            document = Markdown.Parse(markdownWithFrontMatter, FrontMatterPipeline);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return SemanticOverlayImportResult.Failure(
            [
                new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.MarkdownInvalid,
                    "$",
                    $"The Markdown document could not be parsed: {ex.Message}"),
            ]);
        }

        var frontMatter = document.OfType<YamlFrontMatterBlock>().FirstOrDefault();
        if (frontMatter is null)
        {
            return SemanticOverlayImportResult.Failure(
            [
                new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.MissingFrontMatter,
                    "$",
                    "The Markdown document does not contain a YAML front matter block."),
            ]);
        }

        var yaml = frontMatter.Lines.ToString();
        var markdownBody = ExtractMarkdownBody(markdownWithFrontMatter);
        return Import(yaml, markdownBody, catalog);
    }

    /// <summary>
    /// Imports an overlay expressed as separate YAML metadata and Markdown narrative documents.
    /// </summary>
    public static SemanticOverlayImportResult ImportYamlAndMarkdown(string yaml, string markdown, TechnicalCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(yaml);
        ArgumentNullException.ThrowIfNull(markdown);
        ArgumentNullException.ThrowIfNull(catalog);

        return Import(yaml, markdown, catalog);
    }

    private static SemanticOverlayImportResult Import(string yaml, string markdown, TechnicalCatalog catalog)
    {
        var errors = new List<SemanticOverlayValidationError>();

        // Bound the administrator input itself before any parser or schema work: a small compressed or deeply nested
        // document must not turn into an unbounded allocation (TS-04).
        if (yaml.Length > MaxYamlCharacters)
        {
            return SemanticOverlayImportResult.Failure(
            [
                new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.YamlTooLarge,
                    "$",
                    $"The YAML metadata is {yaml.Length:N0} characters, above the limit of {MaxYamlCharacters:N0}."),
            ]);
        }

        if (markdown.Length > MaxMarkdownCharacters)
        {
            return SemanticOverlayImportResult.Failure(
            [
                new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.MarkdownTooLarge,
                    "$",
                    $"The Markdown narrative is {markdown.Length:N0} characters, above the limit of {MaxMarkdownCharacters:N0}."),
            ]);
        }

        JsonNode? jsonNode;
        try
        {
            // SQL-A4: YamlStream.Load builds the whole representation tree recursively. Reject an
            // over-deep/over-wide event stream first; Parser is iterative, so a 400 KB run of '['
            // returns a structured failure instead of a stack overflow (QA TS4-03).
            GuardYamlShape(yaml);
            jsonNode = ParseYamlToJson(yaml);
        }
        catch (NumericScalarOutOfRangeException ex)
        {
            errors.Add(new SemanticOverlayValidationError(
                SemanticOverlayValidationErrorCodes.NumericOutOfRange,
                "$",
                ex.Message));
            return SemanticOverlayImportResult.Failure(errors);
        }
        catch (Exception ex) when (ex is YamlException or NotSupportedException or OverflowException or ArgumentException or InvalidOperationException)
        {
            errors.Add(new SemanticOverlayValidationError(
                SemanticOverlayValidationErrorCodes.YamlSyntaxInvalid,
                "$",
                $"The YAML document could not be parsed: {ex.Message}"));
            return SemanticOverlayImportResult.Failure(errors);
        }

        EvaluationResults evaluation;
        try
        {
            lock (SchemaEvaluationLock)
            {
                evaluation = Schema.Evaluate(jsonNode, new EvaluationOptions { OutputFormat = OutputFormat.List });
            }
        }
        catch (Exception ex) when (ex is OverflowException or ArgumentException or InvalidOperationException)
        {
            // JsonSchema.Net converts numbers to decimal while evaluating. A finite double outside decimal's range,
            // or a non-finite token that slipped through, is a validation result, not a process failure.
            errors.Add(new SemanticOverlayValidationError(
                SemanticOverlayValidationErrorCodes.NumericOutOfRange,
                "$",
                $"A numeric value is outside the range the schema evaluator can represent: {ex.Message}"));
            return SemanticOverlayImportResult.Failure(errors);
        }

        if (!evaluation.IsValid)
        {
            errors.AddRange(ConvertSchemaErrors(evaluation));
        }

        SemanticOverlayDocumentDto? dto = null;
        try
        {
            // The event-stream guard above bounds depth and node count, so this second parser cannot
            // recurse without bound. Still treat any parser/type-shape exception as a structured failure.
            dto = StrictDeserializer.Deserialize<SemanticOverlayDocumentDto>(yaml);
        }
        catch (Exception ex) when (ex is YamlException or ArgumentException or OverflowException or InvalidOperationException)
        {
            errors.Add(new SemanticOverlayValidationError(
                SemanticOverlayValidationErrorCodes.StrictDeserializationFailed,
                "$",
                $"Strict typed YAML deserialization failed: {ex.Message}"));
        }

        if (dto is not null)
        {
            if (string.IsNullOrWhiteSpace(dto.CatalogVersion))
            {
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.CatalogVersionRequired,
                    "$.catalogVersion",
                    "catalogVersion is required and cannot be empty."));
            }

            ValidatePhysicalReferences(dto, catalog, errors);
        }

        if (errors.Count > 0)
        {
            return SemanticOverlayImportResult.Failure(errors);
        }

        try
        {
            return SemanticOverlayImportResult.Success(BuildOverlay(dto!, markdown));
        }
        catch (ArgumentException ex)
        {
            // The domain types reject blank identifiers and texts. Whatever slipped past the schema (blank or
            // whitespace-only values) is a validation result, never an exception that would abort startup.
            return SemanticOverlayImportResult.Failure(
            [
                new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.SchemaViolation,
                    "$",
                    $"The overlay contains a blank value where text is required ({ex.ParamName ?? "unknown"})."),
            ]);
        }
    }

    private static void ValidatePhysicalReferences(
        SemanticOverlayDocumentDto dto,
        TechnicalCatalog catalog,
        List<SemanticOverlayValidationError> errors)
    {
        if (dto.Entities is null)
        {
            return;
        }

        var catalogByIdentity = new Dictionary<PhysicalObjectIdentity, TechnicalEntity>();
        foreach (var entity in catalog.Entities)
        {
            catalogByIdentity[entity.Identity] = entity;
        }

        var seenSources = new HashSet<PhysicalObjectIdentity>();

        for (var entityIndex = 0; entityIndex < dto.Entities.Count; entityIndex++)
        {
            var entityDto = dto.Entities[entityIndex];
            var entityPath = string.Create(CultureInfo.InvariantCulture, $"$.entities[{entityIndex}]");

            if (entityDto is null)
            {
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.SchemaViolation,
                    entityPath,
                    "An entities entry cannot be null."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(entityDto.Source))
            {
                // Already reported as a required-field schema violation; nothing further to check here.
                continue;
            }

            var identity = ParsePhysicalReference(entityDto.Source);
            var physicalEntity = identity is not null && catalogByIdentity.TryGetValue(identity, out var foundEntity)
                ? foundEntity
                : null;

            if (physicalEntity is null)
            {
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.EntitySourceNotFound,
                    $"{entityPath}.source",
                    $"The entity source '{entityDto.Source}' does not resolve to a discovered physical table or view."));
            }
            else if (!seenSources.Add(identity!))
            {
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.EntitySourceDuplicate,
                    $"{entityPath}.source",
                    $"The entity source '{entityDto.Source}' is referenced by more than one overlay entity."));
            }

            var physicalFieldNames = physicalEntity is null
                ? null
                : new HashSet<string>(physicalEntity.Fields.Select(static field => field.Name), StringComparer.Ordinal);

            if (entityDto.Fields is not null)
            {
                foreach (var (fieldKey, fieldDto) in entityDto.Fields)
                {
                    if (fieldDto is null)
                    {
                        errors.Add(new SemanticOverlayValidationError(
                            SemanticOverlayValidationErrorCodes.SchemaViolation,
                            $"{entityPath}.fields.{fieldKey}",
                            "A fields entry cannot be null."));
                        continue;
                    }

                    if (physicalFieldNames is not null && !physicalFieldNames.Contains(fieldKey))
                    {
                        errors.Add(new SemanticOverlayValidationError(
                            SemanticOverlayValidationErrorCodes.FieldNotFound,
                            $"{entityPath}.fields.{fieldKey}",
                            $"The field '{fieldKey}' is not present on the physical entity '{entityDto.Source}'."));
                    }
                }
            }

            if (entityDto.Relationships is null)
            {
                continue;
            }

            foreach (var (relationshipName, relationshipDto) in entityDto.Relationships)
            {
                if (relationshipDto is null)
                {
                    errors.Add(new SemanticOverlayValidationError(
                        SemanticOverlayValidationErrorCodes.SchemaViolation,
                        $"{entityPath}.relationships.{relationshipName}",
                        "A relationships entry cannot be null."));
                    continue;
                }

                ValidateRelationship(entityPath, relationshipName, relationshipDto, entityDto.Source, physicalFieldNames, catalogByIdentity, errors);
            }
        }
    }

    private static void ValidateRelationship(
        string entityPath,
        string relationshipName,
        SemanticOverlayRelationshipDto relationshipDto,
        string entitySource,
        HashSet<string>? physicalFieldNames,
        Dictionary<PhysicalObjectIdentity, TechnicalEntity> catalogByIdentity,
        List<SemanticOverlayValidationError> errors)
    {
        var relationshipPath = $"{entityPath}.relationships.{relationshipName}";

        HashSet<string>? targetFieldNames = null;
        if (!string.IsNullOrWhiteSpace(relationshipDto.Target))
        {
            var targetIdentity = ParsePhysicalReference(relationshipDto.Target);
            var targetEntity = targetIdentity is not null && catalogByIdentity.TryGetValue(targetIdentity, out var foundTarget)
                ? foundTarget
                : null;

            if (targetEntity is null)
            {
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.RelationshipTargetNotFound,
                    $"{relationshipPath}.target",
                    $"The relationship target '{relationshipDto.Target}' does not resolve to a discovered physical table or view."));
            }
            else
            {
                targetFieldNames = new HashSet<string>(targetEntity.Fields.Select(static field => field.Name), StringComparer.Ordinal);
            }
        }

        if (relationshipDto.Join is null)
        {
            return;
        }

        for (var joinIndex = 0; joinIndex < relationshipDto.Join.Count; joinIndex++)
        {
            var pair = relationshipDto.Join[joinIndex];
            var pairPath = string.Create(CultureInfo.InvariantCulture, $"{relationshipPath}.join[{joinIndex}]");

            if (pair is null)
            {
                // The schema already reported the type violation; reference traversal must not dereference it
                // (TS3-01, residual TS-04).
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.SchemaViolation,
                    pairPath,
                    "A join entry cannot be null."));
                continue;
            }

            if (physicalFieldNames is not null
                && !string.IsNullOrWhiteSpace(pair.SourceField)
                && !physicalFieldNames.Contains(pair.SourceField))
            {
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.JoinSourceFieldNotFound,
                    $"{pairPath}.sourceField",
                    $"The join source field '{pair.SourceField}' is not present on the physical entity '{entitySource}'."));
            }

            if (targetFieldNames is not null
                && !string.IsNullOrWhiteSpace(pair.TargetField)
                && !targetFieldNames.Contains(pair.TargetField))
            {
                errors.Add(new SemanticOverlayValidationError(
                    SemanticOverlayValidationErrorCodes.JoinTargetFieldNotFound,
                    $"{pairPath}.targetField",
                    $"The join target field '{pair.TargetField}' is not present on the physical entity '{relationshipDto.Target}'."));
            }
        }
    }

    private static PhysicalObjectIdentity? ParsePhysicalReference(string reference)
    {
        var separatorIndex = reference.IndexOf('.', StringComparison.Ordinal);
        if (separatorIndex <= 0 || separatorIndex == reference.Length - 1)
        {
            return null;
        }

        var schema = reference[..separatorIndex];
        var objectName = reference[(separatorIndex + 1)..];
        return string.IsNullOrWhiteSpace(schema) || string.IsNullOrWhiteSpace(objectName)
            ? null
            : new PhysicalObjectIdentity(schema, objectName);
    }

    private static SemanticOverlay BuildOverlay(SemanticOverlayDocumentDto dto, string markdown)
    {
        var entities = (dto.Entities ?? []).Select(BuildEntity);
        var warnings = (dto.Warnings ?? []).Select(static warning =>
            new SemanticOverlayWarning(warning.Title ?? string.Empty, warning.Content ?? string.Empty));

        return new SemanticOverlay(
            dto.CatalogVersion!,
            entities,
            dto.Name,
            dto.Title,
            dto.Description,
            warnings,
            markdown,
            dto.PublicGuide);
    }

    private static SemanticOverlayEntity BuildEntity(SemanticOverlayEntityDto entityDto)
    {
        var source = ParsePhysicalReference(entityDto.Source!)!;
        var fields = (entityDto.Fields ?? []).Select(static entry =>
            new KeyValuePair<string, SemanticOverlayField>(
                entry.Key,
                new SemanticOverlayField(entry.Value.Name, entry.Value.DisplayName, entry.Value.Description, entry.Value.Aliases)));
        var relationships = (entityDto.Relationships ?? []).Select(static entry =>
            new KeyValuePair<string, SemanticOverlayRelationship>(entry.Key, BuildRelationship(entry.Value)));
        var odata = entityDto.Odata is null
            ? null
            : new SemanticOverlayODataSettings(entityDto.Odata.Enabled, entityDto.Odata.EntitySetName, entityDto.Odata.Key);

        return new SemanticOverlayEntity(
            source,
            entityDto.Name,
            entityDto.DisplayName,
            entityDto.Description,
            entityDto.Aliases,
            entityDto.Exposed,
            odata,
            fields,
            relationships);
    }

    private static SemanticOverlayRelationship BuildRelationship(SemanticOverlayRelationshipDto relationshipDto)
    {
        var target = ParsePhysicalReference(relationshipDto.Target!)!;
        var join = (relationshipDto.Join ?? []).Select(static pair =>
            new SemanticOverlayJoinFieldPair(pair.SourceField!, pair.TargetField!));

        return new SemanticOverlayRelationship(target, join, ParseCardinality(relationshipDto.Cardinality), relationshipDto.Description);
    }

    private static SemanticOverlayCardinality? ParseCardinality(string? value) => value switch
    {
        null => null,
        "one-to-one" => SemanticOverlayCardinality.OneToOne,
        "one-to-many" => SemanticOverlayCardinality.OneToMany,
        "many-to-one" => SemanticOverlayCardinality.ManyToOne,
        "many-to-many" => SemanticOverlayCardinality.ManyToMany,
        _ => throw new InvalidOperationException(
            $"Unexpected cardinality value '{value}' reached overlay construction after passing schema validation."),
    };

    private static string ExtractMarkdownBody(string markdownWithFrontMatter)
    {
        using var reader = new StringReader(markdownWithFrontMatter);

        // The opening front-matter delimiter is already confirmed present (Markdig located the block);
        // discard it and every line up to and including the closing delimiter, then return the rest.
        _ = reader.ReadLine();

        var bodyLines = new List<string>();
        var closedFrontMatter = false;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (!closedFrontMatter)
            {
                var trimmed = line.TrimEnd();
                if (trimmed is "---" or "...")
                {
                    closedFrontMatter = true;
                }

                continue;
            }

            bodyLines.Add(line);
        }

        while (bodyLines.Count > 0 && bodyLines[0].Length == 0)
        {
            bodyLines.RemoveAt(0);
        }

        return string.Join('\n', bodyLines);
    }

    /// <summary>
    /// Pulls the YAML event stream once, before YamlStream.Load builds a recursive representation tree.
    /// The parser itself is iterative, so this is the cheap place to enforce depth and node bounds.
    /// </summary>
    private static void GuardYamlShape(string yaml)
    {
        using var reader = new StringReader(yaml);
        var parser = new Parser(reader);
        var depth = 0;
        var nodes = 0;

        while (parser.MoveNext())
        {
            switch (parser.Current)
            {
                case SequenceStart or MappingStart:
                    depth += 1;
                    nodes += 1;
                    if (depth > MaxYamlDepth)
                    {
                        throw new YamlException($"The YAML document is nested deeper than {MaxYamlDepth} levels.");
                    }

                    break;
                case SequenceEnd or MappingEnd:
                    depth -= 1;
                    break;
                case AnchorAlias:
                    // Aliases and merge keys expand one node into an arbitrary subtree: a 4 KiB document can carry a
                    // multi-gigabyte expansion that a node count alone cannot bound by bytes, and a self-referencing
                    // anchor recurses in the representation loader. No overlay needs them, so they are refused.
                    throw new YamlException("YAML aliases and merge keys are not supported in a catalog overlay.");
                case Scalar:
                    nodes += 1;
                    break;
            }

            if (nodes > MaxYamlNodes)
            {
                throw new YamlException($"The YAML document contains more than {MaxYamlNodes:N0} nodes.");
            }
        }
    }

    private static JsonNode? ParseYamlToJson(string yaml)
    {
        using var reader = new StringReader(yaml);
        var stream = new YamlStream();
        stream.Load(reader);
        if (stream.Documents.Count == 0)
        {
            return new JsonObject();
        }

        var nodeCount = 0;
        return ConvertYamlNode(stream.Documents[0].RootNode, depth: 0, ref nodeCount);
    }

    private static JsonNode? ConvertYamlNode(YamlNode node, int depth, ref int nodeCount)
    {
        if (depth > MaxYamlDepth)
        {
            throw new YamlException($"The YAML document is nested deeper than {MaxYamlDepth} levels.");
        }

        if (++nodeCount > MaxYamlNodes)
        {
            throw new YamlException($"The YAML document contains more than {MaxYamlNodes:N0} nodes.");
        }

        return node switch
        {
            YamlScalarNode scalar => ConvertScalar(scalar),
            YamlSequenceNode sequence => ConvertSequence(sequence, depth + 1, ref nodeCount),
            YamlMappingNode mapping => ConvertMapping(mapping, depth + 1, ref nodeCount),
            _ => throw new NotSupportedException($"Unsupported YAML node type '{node.GetType().Name}'."),
        };
    }

    private static JsonArray ConvertSequence(YamlSequenceNode sequence, int depth, ref int nodeCount)
    {
        var array = new JsonArray();
        foreach (var child in sequence.Children)
        {
            array.Add(ConvertYamlNode(child, depth, ref nodeCount));
        }

        return array;
    }

    private static JsonObject ConvertMapping(YamlMappingNode mapping, int depth, ref int nodeCount)
    {
        var obj = new JsonObject();
        foreach (var entry in mapping.Children)
        {
            var key = entry.Key is YamlScalarNode keyScalar ? keyScalar.Value ?? string.Empty : entry.Key.ToString();
            obj[key] = ConvertYamlNode(entry.Value, depth, ref nodeCount);
        }

        return obj;
    }

    private static JsonValue? ConvertScalar(YamlScalarNode scalar)
    {
        var value = scalar.Value;
        if (value is null)
        {
            return null;
        }

        if (scalar.Style == ScalarStyle.Plain)
        {
            if (value.Length == 0 || string.Equals(value, "null", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (bool.TryParse(value, out var boolValue))
            {
                return JsonValue.Create(boolValue);
            }

            if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var longValue))
            {
                return JsonValue.Create(longValue);
            }

            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var doubleValue))
            {
                // A non-finite token (for example 1e400) is not representable as a JSON number. It is an invalid
                // numeric scalar, not a string, and must not reach the schema evaluator as Infinity.
                if (!double.IsFinite(doubleValue))
                {
                    throw new NumericScalarOutOfRangeException(value);
                }

                return JsonValue.Create(doubleValue);
            }
        }

        return JsonValue.Create(value);
    }

    private static IEnumerable<SemanticOverlayValidationError> ConvertSchemaErrors(EvaluationResults evaluation)
    {
        foreach (var detail in evaluation.Details)
        {
            if (!detail.HasErrors)
            {
                continue;
            }

            var path = JsonPointerPath.ToJsonPath(detail.InstanceLocation);
            foreach (var error in detail.Errors!)
            {
                var message = string.IsNullOrEmpty(error.Key) ? error.Value : $"{error.Key}: {error.Value}";
                yield return new SemanticOverlayValidationError(SemanticOverlayValidationErrorCodes.SchemaViolation, path, message);
            }
        }
    }

    private sealed class NumericScalarOutOfRangeException : Exception
    {
        public NumericScalarOutOfRangeException(string value)
            : base($"The numeric scalar '{value}' is outside the finite range supported by the overlay contract.")
        {
        }
    }

    private static JsonSchema LoadSchema()
    {
        var assembly = typeof(SemanticOverlayImporter).Assembly;
        using var stream = assembly.GetManifestResourceStream("TheSqlODataMcp.Core.Catalog.Schemas.semantic-overlay.v1.schema.json")
            ?? throw new InvalidOperationException("The embedded semantic overlay schema resource was not found.");
        using var reader = new StreamReader(stream);
        return JsonSchema.FromText(reader.ReadToEnd());
    }
}
