using Microsoft.EntityFrameworkCore;
using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// Reads the configured bootstrap overlay files and imports overlay text. Shared by the startup pipeline and by the
/// administrator catalog operations so both enforce the same size bounds and report the same stable error codes.
/// </summary>
internal static class BootstrapOverlayLoader
{
    private const int MaxReportedErrorCodes = 3;

    /// <summary>
    /// The overlay that is in force: the newest administrator-uploaded overlay when one exists (it is what the active
    /// revision was last built from, so a restart or refresh never re-exposes what an administrator hid), otherwise the
    /// configured bootstrap files, otherwise none. Startup and the administrator refresh share this one rule.
    /// </summary>
    public static async Task<(SemanticOverlay? Overlay, string[] Errors)> LoadEffectiveAsync(
        ControlStoreDbContext dbContext,
        CatalogStartupInputs inputs,
        TechnicalCatalog technicalCatalog,
        CancellationToken cancellationToken)
    {
        var uploaded = await dbContext.OverlaySources.AsNoTracking()
            .OrderByDescending(overlay => overlay.Id)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return uploaded is not null
            ? Import(uploaded.MarkdownText, uploaded.YamlText, technicalCatalog)
            : await LoadAsync(inputs, technicalCatalog, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<(SemanticOverlay? Overlay, string[] Errors)> LoadAsync(
        CatalogStartupInputs inputs,
        TechnicalCatalog technicalCatalog,
        CancellationToken cancellationToken)
    {
        if (inputs.BootstrapYamlPath is not null)
        {
            var yaml = await ReadBoundedAsync(inputs.BootstrapYamlPath, StoredOverlaySource.MaxYamlBytes, cancellationToken).ConfigureAwait(false);
            if (yaml is null)
            {
                return (null, ["catalog.bootstrapFileTooLarge"]);
            }

            var markdown = inputs.BootstrapMarkdownPath is null
                ? string.Empty
                : await ReadBoundedAsync(inputs.BootstrapMarkdownPath, StoredOverlaySource.MaxMarkdownBytes, cancellationToken).ConfigureAwait(false);
            if (markdown is null)
            {
                return (null, ["catalog.bootstrapFileTooLarge"]);
            }

            var import = SemanticOverlayImporter.ImportYamlAndMarkdown(yaml, markdown, technicalCatalog);
            return import.Succeeded
                ? (import.Overlay, [])
                : (null, Describe(import));
        }

        if (inputs.BootstrapMarkdownPath is not null)
        {
            var markdown = await ReadBoundedAsync(inputs.BootstrapMarkdownPath, StoredOverlaySource.MaxMarkdownBytes, cancellationToken).ConfigureAwait(false);
            if (markdown is null)
            {
                return (null, ["catalog.bootstrapFileTooLarge"]);
            }

            var import = SemanticOverlayImporter.ImportMarkdownWithFrontMatter(markdown, technicalCatalog);
            return import.Succeeded
                ? (import.Overlay, [])
                : (null, Describe(import));
        }

        return (null, []);
    }

    /// <summary>Imports overlay text (YAML plus Markdown, or Markdown with front matter) against a technical catalog.</summary>
    public static (SemanticOverlay? Overlay, string[] Errors) Import(string markdown, string? yaml, TechnicalCatalog technicalCatalog)
    {
        var import = yaml is null
            ? SemanticOverlayImporter.ImportMarkdownWithFrontMatter(markdown, technicalCatalog)
            : SemanticOverlayImporter.ImportYamlAndMarkdown(yaml, markdown, technicalCatalog);
        return import.Succeeded ? (import.Overlay, []) : (null, Describe(import));
    }

    public static string[] Describe(SemanticOverlayImportResult result) =>
        result.Errors.Take(MaxReportedErrorCodes).Select(static error => error.Code).ToArray();

    private static async Task<string?> ReadBoundedAsync(string path, long maxBytes, CancellationToken cancellationToken)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length > maxBytes)
        {
            return null;
        }

        return await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
    }
}
