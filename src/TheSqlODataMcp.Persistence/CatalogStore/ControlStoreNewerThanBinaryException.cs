namespace TheSqlODataMcp.Persistence.CatalogStore;

/// <summary>
/// The control store was migrated by a newer gateway than this one (it has applied migrations this binary does not
/// know). Running an older binary against it could silently misread or damage state, so the host refuses to start
/// until the matching or a newer version is deployed or a backup of the right age is restored.
/// </summary>
public sealed class ControlStoreNewerThanBinaryException() : InvalidOperationException("The control store was created by a newer version of the gateway.");
