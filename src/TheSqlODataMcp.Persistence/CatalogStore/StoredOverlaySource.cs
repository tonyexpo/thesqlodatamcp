namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// The Markdown (and optional YAML) text of an administrator-uploaded semantic overlay behind an activated catalog
/// revision (SQL-11, ADR 0025), or an empty <em>marker</em> row meaning that revision was built without an uploaded
/// overlay. Only successful activations are logged, and the newest row is the overlay in force (see
/// <see cref="OverlaySourceLog"/>). The text is data and is never injected into tool descriptions or server instructions.
/// </summary>
public sealed class StoredOverlaySource
{
    public const long MaxMarkdownBytes = 8L * 1024 * 1024;
    public const long MaxYamlBytes = 4L * 1024 * 1024;

    private StoredOverlaySource()
    {
        MarkdownText = null!;
    }

    public StoredOverlaySource(DateTimeOffset uploadedAt, string markdownText, string? yamlText, long? revisionId)
    {
        ArgumentNullException.ThrowIfNull(markdownText);
        UploadedAt = uploadedAt;
        MarkdownText = markdownText;
        YamlText = yamlText;
        RevisionId = revisionId;
    }

    public long Id { get; private set; }

    public DateTimeOffset UploadedAt { get; private set; }

    /// <summary>Markdown with YAML front matter when <see cref="YamlText"/> is null; otherwise the Markdown body only.</summary>
    public string MarkdownText { get; private set; }

    public string? YamlText { get; private set; }

    /// <summary>The catalog revision this overlay produced.</summary>
    public long? RevisionId { get; private set; }
}
