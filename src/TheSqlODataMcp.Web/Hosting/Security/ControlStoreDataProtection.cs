using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Persistence.Security;

namespace TheSqlODataMcp.Web.Hosting.Security;

/// <summary>Stores the Data Protection key ring in the control store; the secret inside every element is encrypted.</summary>
public sealed class ControlStoreXmlRepository(IServiceScopeFactory scopeFactory) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ControlStoreDbContext>();
        return dbContext.DataProtectionKeys.AsNoTracking().ToList()
            .Select(static key => XElement.Parse(key.Xml))
            .ToArray();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<ControlStoreDbContext>();
        var name = string.IsNullOrWhiteSpace(friendlyName) ? Guid.NewGuid().ToString("N") : friendlyName;
        if (dbContext.DataProtectionKeys.Any(key => key.FriendlyName == name))
        {
            return;
        }

        dbContext.DataProtectionKeys.Add(new StoredDataProtectionKey(name, element.ToString(SaveOptions.DisableFormatting)));
        dbContext.SaveChanges();
    }
}

/// <summary>Encrypts a Data Protection element with a key derived from the gateway master secret.</summary>
public sealed class ControlStoreXmlEncryptor(GatewayKeyMaterialHolder holder) : IXmlEncryptor
{
    internal const string Purpose = "data-protection-xml-v1";

    public EncryptedXmlInfo Encrypt(XElement plaintextElement)
    {
        ArgumentNullException.ThrowIfNull(plaintextElement);
        var key = (holder.Material ?? throw new InvalidOperationException("The key material is not loaded.")).Derive(Purpose);
        var sealedValue = SecretBox.Seal(
            System.Text.Encoding.UTF8.GetBytes(plaintextElement.ToString(SaveOptions.DisableFormatting)),
            key,
            Purpose);
        var element = new XElement("encryptedKey", new XElement("value", sealedValue));
        return new EncryptedXmlInfo(element, typeof(ControlStoreXmlDecryptor));
    }
}

/// <summary>Counterpart of <see cref="ControlStoreXmlEncryptor"/>; the key ring instantiates it with the service provider.</summary>
public sealed class ControlStoreXmlDecryptor(IServiceProvider services) : IXmlDecryptor
{
    public XElement Decrypt(XElement encryptedElement)
    {
        ArgumentNullException.ThrowIfNull(encryptedElement);
        var material = services.GetRequiredService<GatewayKeyMaterialHolder>().Material
            ?? throw new System.Security.Cryptography.CryptographicException("The key material is not loaded.");
        var value = encryptedElement.Element("value")?.Value
            ?? throw new System.Security.Cryptography.CryptographicException("The protected key is not valid.");
        var plaintext = SecretBox.Open(value, material.Derive(ControlStoreXmlEncryptor.Purpose), ControlStoreXmlEncryptor.Purpose);
        return XElement.Parse(System.Text.Encoding.UTF8.GetString(plaintext));
    }
}

/// <summary>Wires the repository and encryptor into Data Protection's key management.</summary>
public sealed class ControlStoreKeyManagementSetup(IServiceProvider services) : IConfigureOptions<KeyManagementOptions>
{
    public void Configure(KeyManagementOptions options)
    {
        options.XmlRepository = services.GetRequiredService<ControlStoreXmlRepository>();
        options.XmlEncryptor = services.GetRequiredService<ControlStoreXmlEncryptor>();
    }
}
