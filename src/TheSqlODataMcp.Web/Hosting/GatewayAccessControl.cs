namespace TheSqlODataMcp.Web.Hosting;

/// <summary>
/// Names of the access-control policy shared by every data adapter. Authentication is OpenIddict token validation
/// (SQL-10, ADR 0024): with no valid access token the policy fails and the route answers 401, so no data is ever
/// exposed anonymously.
/// </summary>
public static class GatewayAccess
{
    public const string ApiPolicy = "GatewayApi";
}
