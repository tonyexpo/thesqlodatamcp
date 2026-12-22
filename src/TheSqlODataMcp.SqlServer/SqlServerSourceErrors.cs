using TheSqlODataMcp.Core.Catalog;

namespace TheSqlODataMcp.SqlServer;

/// <summary>
/// Maps SQL Server error numbers to the permanent-versus-transient source failure classification (Q3-03). 18456 is a
/// failed login (SQL Server also reports an offline, recovering or missing database that way); 229, 230, 262, 297,
/// 300 and 916 are missing permissions or an inaccessible database for the login. Everything else, including timeouts
/// and network errors, stays transient.
/// </summary>
public static class SqlServerSourceErrors
{
    public static (string Code, bool Permanent) Classify(IEnumerable<int> errorNumbers)
    {
        ArgumentNullException.ThrowIfNull(errorNumbers);
        var permission = false;
        foreach (var number in errorNumbers)
        {
            switch (number)
            {
                case 18456:
                    return (CatalogSourceUnavailableException.LoginFailedCode, true);
                case 229 or 230 or 262 or 297 or 300 or 916:
                    permission = true;
                    break;
            }
        }

        return permission
            ? (CatalogSourceUnavailableException.PermissionDeniedCode, true)
            : (CatalogSourceUnavailableException.UnavailableCode, false);
    }
}
