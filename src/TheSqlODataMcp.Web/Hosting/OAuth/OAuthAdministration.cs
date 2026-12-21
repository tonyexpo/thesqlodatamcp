using System.Globalization;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace TheSqlODataMcp.Web.Hosting.OAuth;

/// <summary>A registered client as shown to administrators. It carries no secret and no token value.</summary>
public sealed record OAuthClientSummary(string Id, string ClientId, string Name, DateTimeOffset? CreatedAt, int Authorizations, int ActiveTokens);

/// <summary>An authorization grant as shown to administrators.</summary>
public sealed record OAuthAuthorizationSummary(string Id, string ClientDisplayName, string Subject, string Status, DateTimeOffset? CreatedAt);

/// <summary>
/// Administrative revocation (handoff §14): one token, one authorization grant, every grant of a client, a client, the
/// grants an approval token authorized, or every session. Tokens are reference tokens whose status is checked on every
/// request, so each operation is effective on the next request and after a restart.
/// </summary>
public sealed class OAuthAdministration(
    IOpenIddictApplicationManager applications,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens)
{
    private const int PageSize = 500;

    /// <summary>Every registered client, paged: the registration limit may exceed one page, and revoke-all must reach them all.</summary>
    private async IAsyncEnumerable<object> AllApplicationsAsync([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var offset = 0; ; offset += PageSize)
        {
            var count = 0;
            await foreach (var application in applications.ListAsync(PageSize, offset, cancellationToken).ConfigureAwait(false))
            {
                count++;
                yield return application;
            }

            if (count < PageSize)
            {
                yield break;
            }
        }
    }

    public async Task<IReadOnlyList<OAuthClientSummary>> ListClientsAsync(CancellationToken cancellationToken)
    {
        var result = new List<OAuthClientSummary>();
        await foreach (var application in AllApplicationsAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = (await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false))!;
            var properties = await applications.GetPropertiesAsync(application, cancellationToken).ConfigureAwait(false);
            DateTimeOffset? createdAt = properties.TryGetValue(ClientRegistrationService.CreatedAtProperty, out var created)
                && DateTimeOffset.TryParse(created.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed)
                ? parsed
                : null;

            var authorizationCount = 0;
            await foreach (var authorization in authorizations.FindByApplicationIdAsync(id, cancellationToken).ConfigureAwait(false))
            {
                _ = authorization;
                authorizationCount++;
            }

            var activeTokens = 0;
            await foreach (var token in tokens.FindByApplicationIdAsync(id, cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(await tokens.GetStatusAsync(token, cancellationToken).ConfigureAwait(false), Statuses.Valid, StringComparison.Ordinal))
                {
                    activeTokens++;
                }
            }

            result.Add(new OAuthClientSummary(
                id,
                (await applications.GetClientIdAsync(application, cancellationToken).ConfigureAwait(false))!,
                await applications.GetDisplayNameAsync(application, cancellationToken).ConfigureAwait(false) ?? string.Empty,
                createdAt,
                authorizationCount,
                activeTokens));
        }

        return result;
    }

    public async Task<IReadOnlyList<OAuthAuthorizationSummary>> ListAuthorizationsAsync(CancellationToken cancellationToken)
    {
        var result = new List<OAuthAuthorizationSummary>();
        await foreach (var application in AllApplicationsAsync(cancellationToken).ConfigureAwait(false))
        {
            var applicationId = (await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false))!;
            var name = await applications.GetDisplayNameAsync(application, cancellationToken).ConfigureAwait(false) ?? string.Empty;
            await foreach (var authorization in authorizations.FindByApplicationIdAsync(applicationId, cancellationToken).ConfigureAwait(false))
            {
                result.Add(new OAuthAuthorizationSummary(
                    (await authorizations.GetIdAsync(authorization, cancellationToken).ConfigureAwait(false))!,
                    name,
                    await authorizations.GetSubjectAsync(authorization, cancellationToken).ConfigureAwait(false) ?? string.Empty,
                    await authorizations.GetStatusAsync(authorization, cancellationToken).ConfigureAwait(false) ?? string.Empty,
                    await authorizations.GetCreationDateAsync(authorization, cancellationToken).ConfigureAwait(false)));
            }
        }

        return result;
    }

    /// <summary>Revokes one token by its identifier (never by its value).</summary>
    public async Task<bool> RevokeTokenAsync(string tokenId, CancellationToken cancellationToken)
    {
        var token = await tokens.FindByIdAsync(tokenId, cancellationToken).ConfigureAwait(false);
        return token is not null && await tokens.TryRevokeAsync(token, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Revokes an authorization grant and every token issued under it.</summary>
    public async Task<bool> RevokeAuthorizationAsync(string authorizationId, CancellationToken cancellationToken)
    {
        var authorization = await authorizations.FindByIdAsync(authorizationId, cancellationToken).ConfigureAwait(false);
        if (authorization is null)
        {
            return false;
        }

        await authorizations.TryRevokeAsync(authorization, cancellationToken).ConfigureAwait(false);
        await foreach (var token in tokens.FindByAuthorizationIdAsync(authorizationId, cancellationToken).ConfigureAwait(false))
        {
            await tokens.TryRevokeAsync(token, cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    public async Task<bool> ClientExistsAsync(string applicationId, CancellationToken cancellationToken) =>
        await applications.FindByIdAsync(applicationId, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>Revokes every grant and token of one client, keeping the registration.</summary>
    public async Task<int> RevokeClientGrantsAsync(string applicationId, CancellationToken cancellationToken)
    {
        var count = 0;
        await foreach (var authorization in authorizations.FindByApplicationIdAsync(applicationId, cancellationToken).ConfigureAwait(false))
        {
            await authorizations.TryRevokeAsync(authorization, cancellationToken).ConfigureAwait(false);
            count++;
        }

        await foreach (var token in tokens.FindByApplicationIdAsync(applicationId, cancellationToken).ConfigureAwait(false))
        {
            await tokens.TryRevokeAsync(token, cancellationToken).ConfigureAwait(false);
        }

        return count;
    }

    /// <summary>Deletes a registered client together with its grants and tokens (the store cascades).</summary>
    public async Task<bool> DeleteClientAsync(string applicationId, CancellationToken cancellationToken)
    {
        var application = await applications.FindByIdAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return false;
        }

        // The store removes the client's authorizations and tokens with it, so no session of a deleted client survives.
        await applications.DeleteAsync(application, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Revokes every grant and token that the given approval token authorized.</summary>
    public async Task<int> RevokeApprovalTokenSessionsAsync(Guid approvalTokenId, CancellationToken cancellationToken)
    {
        var subject = approvalTokenId.ToString("D");
        var count = 0;
        await foreach (var authorization in authorizations.FindBySubjectAsync(subject, cancellationToken).ConfigureAwait(false))
        {
            await authorizations.TryRevokeAsync(authorization, cancellationToken).ConfigureAwait(false);
            count++;
        }

        await foreach (var token in tokens.FindBySubjectAsync(subject, cancellationToken).ConfigureAwait(false))
        {
            await tokens.TryRevokeAsync(token, cancellationToken).ConfigureAwait(false);
        }

        return count;
    }

    /// <summary>Revokes every OAuth session of every client.</summary>
    public async Task<int> RevokeAllSessionsAsync(CancellationToken cancellationToken)
    {
        var count = 0;
        await foreach (var application in AllApplicationsAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = (await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false))!;
            count += await RevokeClientGrantsAsync(id, cancellationToken).ConfigureAwait(false);
        }

        return count;
    }
}
