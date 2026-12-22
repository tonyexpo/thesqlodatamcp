namespace TheSqlODataMcp.Persistence.Security;

/// <summary>One ASP.NET Core Data Protection key-ring element. <see cref="Xml"/> is stored encrypted, never as clear XML.</summary>
public sealed class StoredDataProtectionKey
{
    private StoredDataProtectionKey()
    {
        FriendlyName = null!;
        Xml = null!;
    }

    public StoredDataProtectionKey(string friendlyName, string xml)
    {
        FriendlyName = friendlyName;
        Xml = xml;
    }

    public int Id { get; private set; }

    public string FriendlyName { get; private set; }

    public string Xml { get; private set; }
}
