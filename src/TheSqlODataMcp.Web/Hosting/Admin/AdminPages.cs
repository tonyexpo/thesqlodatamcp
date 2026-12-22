using System.Globalization;
using System.Text;
using TheSqlODataMcp.Persistence.CatalogStore;
using TheSqlODataMcp.Persistence.Security;
using TheSqlODataMcp.Web.Hosting.OAuth;
using static TheSqlODataMcp.Web.Hosting.Pages.HtmlPage;

namespace TheSqlODataMcp.Web.Hosting.Admin;

/// <summary>
/// Server-rendered backoffice pages (SQL-11). Everything dynamic is HTML-encoded by <see cref="Html"/>; no page ever
/// shows a token value, a connection string, SQL, a provider message or file content, only identifiers, counts and
/// stable codes. There is deliberately no script, no raw SQL box and no way to list a token secret.
/// </summary>
internal static class AdminPages
{
    public const string AntiforgeryField = OAuthEndpoints.AntiforgeryFormField;

    private static readonly Dictionary<string, string> Notices = new(StringComparer.Ordinal)
    {
        ["token-revoked"] = "Approval token revoked together with the sessions it authorized.",
        ["authorization-revoked"] = "Authorization revoked.",
        ["client-revoked"] = "All grants of the client were revoked.",
        ["client-deleted"] = "Client deleted.",
        ["sessions-revoked"] = "Every OAuth session was revoked.",
        ["signed-out"] = "You were signed out.",
        ["not-found"] = "The item no longer exists.",
        ["busy"] = "Another backoffice operation is running; try again in a moment.",
    };

    private static readonly Dictionary<string, string> Codes = new(StringComparer.Ordinal)
    {
        ["source.ok"] = "The source answered and the gateway identity may read the catalog.",
        ["source.unavailable"] = "The source could not be reached (network, timeout or server down). Transient.",
        ["source.timeout"] = "The source did not answer within 30 seconds.",
        ["source.loginFailed"] = "The source rejected the gateway login or the database is not accessible (wrong credentials, missing, offline or still recovering). Fix it, then refresh.",
        ["source.permissionDenied"] = "The gateway login lacks a required permission or database access. Fix the grants, then refresh.",
        ["control-store.unavailable"] = "The control store is busy or unavailable; retry.",
        ["catalog.invalid"] = "The catalog is invalid.",
        ["catalog.storedInvalid"] = "The stored revision cannot be read back.",
        ["catalog.noValidRevision"] = "No stored revision is valid; upload an overlay or refresh from the source.",
        ["catalog.revisionNotFound"] = "That revision no longer exists.",
        ["catalog.revisionNotActivatable"] = "That revision failed validation or cannot be read back, so it cannot be activated.",
        ["catalog.activationRejected"] = "The activation time must be later than the active revision's (clock moved backwards).",
        ["catalog.bootstrapUnreadable"] = "The configured bootstrap overlay file could not be read.",
        ["catalog.bootstrapFileTooLarge"] = "An overlay exceeds the size limit.",
        ["catalog.uploadTooLarge"] = "An uploaded file exceeds the size limit (Markdown 8 MiB, YAML 4 MiB).",
        ["catalog.uploadMissing"] = "Choose a Markdown file to upload.",
        ["catalog.uploadNotText"] = "The upload is not valid UTF-8 text.",
        ["catalog.uploadInvalid"] = "The upload could not be read.",
    };

    public static string Describe(string code) =>
        Codes.TryGetValue(code, out var text) ? text : code.StartsWith("overlay.", StringComparison.Ordinal) ? "The overlay was rejected (" + code + ")." : code;

    public static string NoticeFor(string? key) =>
        key is not null && Notices.TryGetValue(key, out var text) ? "<p class=\"notice\" role=\"status\">" + Html(text) + "</p>" : string.Empty;

    public static string Layout(string csrf, string heading, string bodyHtml, string? noticeKey = null)
    {
        var builder = new StringBuilder();
        builder.Append("<nav><a href=\"/admin\">Dashboard</a><a href=\"/admin/oauth\">OAuth</a><a href=\"/admin/tokens\">Approval tokens</a><a href=\"/admin/catalog\">Catalog</a><a href=\"/admin/audit\">Audit</a>");
        builder.Append(Form("/admin/logout", csrf, "<button class=\"secondary\" type=\"submit\">Sign out</button>", inline: true));
        builder.Append("</nav><h1>").Append(Html(heading)).Append("</h1>").Append(NoticeFor(noticeKey)).Append(bodyHtml);
        return builder.ToString();
    }

    public static string Form(string action, string csrf, string inner, bool inline = false, string? enctype = null) =>
        "<form method=\"post\" action=\"" + Html(action) + "\"" + (inline ? " class=\"inline\"" : string.Empty)
        + (enctype is null ? string.Empty : " enctype=\"" + enctype + "\"") + " autocomplete=\"off\">"
        + "<input type=\"hidden\" name=\"" + AntiforgeryField + "\" value=\"" + Html(csrf) + "\">" + inner + "</form>";

    public static string Hidden(string name, string value) =>
        "<input type=\"hidden\" name=\"" + Html(name) + "\" value=\"" + Html(value) + "\">";

    public static string LoginPage(string csrf, string? error)
    {
        var body = new StringBuilder("<h1>Backoffice sign-in</h1>");
        if (error is not null)
        {
            body.Append("<p class=\"error\" role=\"alert\">").Append(Html(error)).Append("</p>");
        }

        body.Append(Form(
            AdminAccess.LoginPath,
            csrf,
            "<label for=\"bootstrap_token\">Administrator token</label>"
            + "<input id=\"bootstrap_token\" name=\"bootstrap_token\" type=\"password\" required maxlength=\"" + AdminAccess.MaxTokenLength + "\" autocomplete=\"off\">"
            + "<p><button type=\"submit\">Sign in</button></p>"));
        body.Append("<p class=\"muted\">Sessions last " + AdminAccess.SessionMinutes + " minutes and cannot be extended.</p>");
        return body.ToString();
    }

    public static string Dashboard(string csrf, GatewayStatus status, bool oauthEnabled, bool sourceModeDisabled, int approvalTokens, int clients, IReadOnlyList<AdminAuditEntry> recent)
    {
        var body = new StringBuilder();
        body.Append("<h2>Gateway</h2><table><tbody>");
        Row(body, "Status", status.IsReady ? "ready" : "not ready" + (status.Reason is null ? string.Empty : " (" + status.Reason + ")"));
        Row(body, "Active catalog revision", status.CatalogRevision?.ToString(CultureInfo.InvariantCulture) ?? "none");
        Row(body, "Exposed entities", status.EntityCount.ToString(CultureInfo.InvariantCulture));
        Row(body, "Catalog activated", status.CatalogActivatedAt is { } at ? at.ToString("u", CultureInfo.InvariantCulture) : "never");
        Row(body, "OAuth", oauthEnabled ? "enabled" : "disabled (set Hosting:PublicBaseUrl)");
        Row(body, "Catalog source", sourceModeDisabled ? "not introspected at startup (Disabled mode)" : "SQL Server, read-only identity");
        Row(body, "Approval tokens", approvalTokens.ToString(CultureInfo.InvariantCulture));
        Row(body, "Registered OAuth clients", clients.ToString(CultureInfo.InvariantCulture));
        body.Append("</tbody></table>");
        body.Append("<h2>Source</h2>").Append(Form("/admin/source/test", csrf, "<button type=\"submit\">Test source connection</button>"));
        body.Append("<p class=\"muted\">The test introspects the catalog once, with a 30-second limit, and reports only a result code.</p>");
        body.Append("<h2>Recent activity</h2>");
        AuditTable(body, recent.Take(5).ToArray());
        return body.ToString();
    }

    public static string SourceResult(string csrf, SourceTestResult result)
    {
        var body = new StringBuilder();
        body.Append(result.Reachable ? "<p class=\"notice\" role=\"status\">" : "<p class=\"error\" role=\"alert\">").Append(Html(Describe(result.Code))).Append("</p>");
        body.Append("<p>Result code: <code>").Append(Html(result.Code)).Append("</code>");
        if (result.Reachable)
        {
            body.Append(" · ").Append(Html(result.EntityCount)).Append(" source entities discovered");
        }
        else if (result.Permanent)
        {
            body.Append(" · permanent until an operator fixes the source login or permissions");
        }

        body.Append("</p>").Append(Form("/admin/source/test", csrf, "<button type=\"submit\">Test again</button>"));
        return body.ToString();
    }

    public static string OAuth(string csrf, bool oauthEnabled, IReadOnlyList<OAuthClientSummary> clients, IReadOnlyList<OAuthAuthorizationSummary> authorizations)
    {
        var body = new StringBuilder();
        if (!oauthEnabled)
        {
            body.Append("<p class=\"muted\">OAuth is disabled because <code>Hosting:PublicBaseUrl</code> is not set.</p>");
        }

        body.Append("<h2>Clients</h2>");
        if (clients.Count == 0)
        {
            body.Append("<p class=\"muted\">No client has registered.</p>");
        }
        else
        {
            body.Append("<table><thead><tr><th>Name</th><th>Client id</th><th>Created</th><th>Grants</th><th>Active tokens</th><th></th></tr></thead><tbody>");
            foreach (var client in clients)
            {
                body.Append("<tr><td>").Append(Html(client.Name)).Append("</td><td><code>").Append(Html(client.ClientId)).Append("</code></td><td>")
                    .Append(Html(client.CreatedAt?.ToString("u", CultureInfo.InvariantCulture))).Append("</td><td>").Append(Html(client.Authorizations))
                    .Append("</td><td>").Append(Html(client.ActiveTokens)).Append("</td><td>")
                    .Append(Form("/admin/oauth/revoke-client", csrf, Hidden("id", client.Id) + "<button class=\"secondary\" type=\"submit\">Revoke grants</button>", inline: true))
                    .Append(' ')
                    .Append(Form("/admin/oauth/delete-client", csrf, Hidden("id", client.Id) + "<button class=\"danger\" type=\"submit\">Delete</button>", inline: true))
                    .Append("</td></tr>");
            }

            body.Append("</tbody></table>");
        }

        body.Append("<h2>Authorizations</h2>");
        if (authorizations.Count == 0)
        {
            body.Append("<p class=\"muted\">No authorization has been granted.</p>");
        }
        else
        {
            body.Append("<table><thead><tr><th>Client</th><th>Approval token</th><th>Status</th><th>Granted</th><th></th></tr></thead><tbody>");
            foreach (var authorization in authorizations)
            {
                body.Append("<tr><td>").Append(Html(authorization.ClientDisplayName)).Append("</td><td><code>").Append(Html(authorization.Subject)).Append("</code></td><td>")
                    .Append(Html(authorization.Status)).Append("</td><td>").Append(Html(authorization.CreatedAt?.ToString("u", CultureInfo.InvariantCulture))).Append("</td><td>");
                if (string.Equals(authorization.Status, "valid", StringComparison.OrdinalIgnoreCase))
                {
                    body.Append(Form("/admin/oauth/revoke-authorization", csrf, Hidden("id", authorization.Id) + "<button class=\"secondary\" type=\"submit\">Revoke</button>", inline: true));
                }

                body.Append("</td></tr>");
            }

            body.Append("</tbody></table>");
        }

        body.Append("<h2>Emergency</h2>").Append(Form("/admin/oauth/revoke-all", csrf, "<button class=\"danger\" type=\"submit\">Revoke every OAuth session</button>"));
        body.Append("<p class=\"muted\">Revocation takes effect on the next request and survives a restart. Token values are never shown.</p>");
        return body.ToString();
    }

    public static string Tokens(string csrf, IReadOnlyList<ApprovalTokenSummary> tokens, DateTimeOffset now, string? error)
    {
        var body = new StringBuilder();
        if (error is not null)
        {
            body.Append("<p class=\"error\" role=\"alert\">").Append(Html(error)).Append("</p>");
        }

        body.Append("<h2>Create</h2>").Append(Form(
            "/admin/tokens/create",
            csrf,
            "<label for=\"name\">Name (who will use it)</label><input id=\"name\" name=\"name\" type=\"text\" required maxlength=\"" + ApprovalTokenStore.MaxNameLength + "\">"
            + "<label for=\"days\">Expires after (days, optional)</label><input id=\"days\" name=\"days\" type=\"text\" inputmode=\"numeric\" maxlength=\"3\">"
            + "<p><button type=\"submit\">Create approval token</button></p>"));
        body.Append("<p class=\"muted\">The secret is shown once and cannot be retrieved later. It authorizes OAuth clients; it never reads data by itself.</p>");
        body.Append("<h2>Existing</h2>");
        if (tokens.Count == 0)
        {
            body.Append("<p class=\"muted\">No approval token yet.</p>");
        }
        else
        {
            body.Append("<table><thead><tr><th>Name</th><th>Id</th><th>Created</th><th>Expires</th><th>Last used</th><th>State</th><th></th></tr></thead><tbody>");
            foreach (var token in tokens)
            {
                var state = token.RevokedAt is not null ? "revoked" : token.ExpiresAt is { } expiry && expiry <= now ? "expired" : "active";
                body.Append("<tr><td>").Append(Html(token.Name)).Append("</td><td><code>").Append(Html(token.Id)).Append("</code></td><td>")
                    .Append(Html(token.CreatedAt.ToString("u", CultureInfo.InvariantCulture))).Append("</td><td>")
                    .Append(Html(token.ExpiresAt?.ToString("u", CultureInfo.InvariantCulture) ?? "never")).Append("</td><td>")
                    .Append(Html(token.LastUsedAt?.ToString("u", CultureInfo.InvariantCulture) ?? "never")).Append("</td><td>").Append(Html(state)).Append("</td><td>");
                if (state == "active")
                {
                    body.Append(Form("/admin/tokens/revoke", csrf, Hidden("id", token.Id.ToString("D")) + "<button class=\"danger\" type=\"submit\">Revoke</button>", inline: true));
                }

                body.Append("</td></tr>");
            }

            body.Append("</tbody></table>");
        }

        return body.ToString();
    }

    public static string CreatedToken(string csrf, CreatedApprovalToken created)
    {
        var body = new StringBuilder();
        body.Append("<p class=\"notice\" role=\"status\">Approval token <strong>").Append(Html(created.Name)).Append("</strong> created. Copy the secret now: it is shown only once.</p>");
        body.Append("<p class=\"secret\" id=\"secret\">").Append(Html(created.Secret)).Append("</p>");
        body.Append("<p class=\"muted\">Id <code>").Append(Html(created.Id)).Append("</code> · expires ").Append(Html(created.ExpiresAt?.ToString("u", CultureInfo.InvariantCulture) ?? "never")).Append("</p>");
        body.Append("<p><a href=\"/admin/tokens\">Back to approval tokens</a></p>");
        _ = csrf;
        return body.ToString();
    }

    public static string Catalog(string csrf, GatewayStatus status, IReadOnlyList<CatalogRevisionSummary> revisions, string overlayInForce)
    {
        var body = new StringBuilder();
        body.Append("<p>Status: <strong>").Append(Html(status.IsReady ? "ready" : "not ready" + (status.Reason is null ? string.Empty : " (" + status.Reason + ")")))
            .Append("</strong> · active revision ").Append(Html(status.CatalogRevision?.ToString(CultureInfo.InvariantCulture) ?? "none"))
            .Append(" · ").Append(Html(status.EntityCount)).Append(" exposed entities</p>");

        body.Append("<h2>Semantic overlay</h2><p class=\"muted\">In force: ").Append(Html(overlayInForce))
            .Append(". An uploaded overlay takes precedence over the bootstrap files at restart and on refresh.</p>").Append(Form(
            "/admin/catalog/overlay",
            csrf,
            "<label for=\"markdown\">Markdown (with YAML front matter, or the Markdown body when a YAML file is given)</label>"
            + "<input id=\"markdown\" name=\"markdown\" type=\"file\" accept=\".md,text/markdown,text/plain\">"
            + "<label for=\"yaml\">YAML (optional)</label><input id=\"yaml\" name=\"yaml\" type=\"file\" accept=\".yaml,.yml,text/yaml,text/plain\">"
            + "<p><button type=\"submit\" name=\"mode\" value=\"validate\" class=\"secondary\">Validate only</button> "
            + "<button type=\"submit\" name=\"mode\" value=\"activate\">Validate and activate</button></p>",
            enctype: "multipart/form-data"));
        body.Append("<p class=\"muted\">An invalid overlay never changes what is served: the last valid revision stays active.</p>");

        body.Append("<h2>Operations</h2><p>")
            .Append(Form("/admin/catalog/refresh", csrf, "<button type=\"submit\">Refresh technical catalog</button>", inline: true)).Append(' ')
            .Append(Form("/admin/catalog/recover", csrf, "<button class=\"secondary\" type=\"submit\">Recover last valid revision</button>", inline: true)).Append(' ')
            .Append("<a href=\"/admin/catalog/export\">Export active catalog (JSON)</a></p>");

        body.Append("<h2>Revisions</h2>");
        if (revisions.Count == 0)
        {
            body.Append("<p class=\"muted\">No revision has been stored yet.</p>");
        }
        else
        {
            body.Append("<table><thead><tr><th>Id</th><th>Created</th><th>Status</th><th>Activated</th><th></th></tr></thead><tbody>");
            foreach (var revision in revisions)
            {
                body.Append("<tr><td>").Append(Html(revision.Id)).Append(revision.IsActive ? " <strong>(active)</strong>" : string.Empty).Append("</td><td>")
                    .Append(Html(revision.CreatedAt.ToString("u", CultureInfo.InvariantCulture))).Append("</td><td>")
                    .Append(revision.Succeeded ? "valid" : "failed: " + Html(string.Join(", ", revision.ErrorCodes))).Append("</td><td>")
                    .Append(Html(revision.ActivatedAt?.ToString("u", CultureInfo.InvariantCulture) ?? "never")).Append("</td><td>");
                if (revision.Succeeded && !revision.IsActive)
                {
                    body.Append(Form("/admin/catalog/activate", csrf, Hidden("revision", revision.Id.ToString(CultureInfo.InvariantCulture)) + "<button class=\"secondary\" type=\"submit\">Activate</button>", inline: true));
                }

                body.Append("</td></tr>");
            }

            body.Append("</tbody></table>");
        }

        body.Append(Form("/admin/catalog/prune", csrf, "<p><button class=\"secondary\" type=\"submit\">Prune old revisions (keep the newest " + CatalogAdministration.DefaultRetainedRevisions + ", the active and the last valid)</button></p>"));
        return body.ToString();
    }

    public static string CatalogResult(string csrf, CatalogAdminResult result, string operation)
    {
        var body = new StringBuilder();
        var good = result.Outcome is CatalogAdminOutcome.Activated or CatalogAdminOutcome.Valid or CatalogAdminOutcome.NothingToRecover;
        body.Append(good ? "<p class=\"notice\" role=\"status\">" : "<p class=\"error\" role=\"alert\">");
        body.Append(Html(operation)).Append(": ").Append(Html(Outcome(result)));
        body.Append("</p>");
        if (result.ErrorCodes.Count > 0)
        {
            body.Append("<ul>");
            foreach (var code in result.ErrorCodes)
            {
                body.Append("<li><code>").Append(Html(code)).Append("</code> — ").Append(Html(Describe(code))).Append("</li>");
            }

            body.Append("</ul>");
        }

        if (result.RevisionId is { } revision)
        {
            body.Append("<p>Active revision <strong>").Append(Html(revision)).Append("</strong> · ").Append(Html(result.EntityCount)).Append(" exposed entities.</p>");
        }
        else if (result.Outcome == CatalogAdminOutcome.Valid)
        {
            body.Append("<p>The overlay merges cleanly into ").Append(Html(result.EntityCount)).Append(" exposed entities. Nothing was stored.</p>");
        }

        body.Append("<p><a href=\"/admin/catalog\">Back to the catalog</a></p>");
        _ = csrf;
        return body.ToString();
    }

    public static string Audit(IReadOnlyList<AdminAuditEntry> entries)
    {
        var body = new StringBuilder();
        AuditTable(body, entries);
        body.Append("<p class=\"muted\">The newest events; the store keeps the last " + AdminAuditStore.MaxRetainedEvents + ". Events carry identifiers and counts only.</p>");
        return body.ToString();
    }

    public static string Busy(string csrf) => Layout(csrf, "Busy", "<p class=\"error\" role=\"alert\">Another backoffice operation is running. Try again in a moment.</p>");

    private static string Outcome(CatalogAdminResult result) => result.Outcome switch
    {
        CatalogAdminOutcome.Activated => "done, the revision is active and served",
        CatalogAdminOutcome.Valid => "valid",
        CatalogAdminOutcome.Rejected => "rejected, the active revision is unchanged",
        CatalogAdminOutcome.NotFound => "not found",
        CatalogAdminOutcome.SourceUnavailable => "the source is unavailable",
        CatalogAdminOutcome.SourceRejected => "the source rejected the gateway identity",
        CatalogAdminOutcome.NothingToRecover => "nothing to recover, the active revision is valid and is being served",
        CatalogAdminOutcome.NoValidRevision => "no valid revision to recover",
        CatalogAdminOutcome.StoreUnavailable => "the control store is unavailable",
        _ => "unknown",
    };

    private static void AuditTable(StringBuilder body, IReadOnlyList<AdminAuditEntry> entries)
    {
        if (entries.Count == 0)
        {
            body.Append("<p class=\"muted\">No activity recorded.</p>");
            return;
        }

        body.Append("<table><thead><tr><th>Time (UTC)</th><th>Action</th><th>Outcome</th><th>Details</th></tr></thead><tbody>");
        foreach (var entry in entries)
        {
            body.Append("<tr><td>").Append(Html(entry.Timestamp.ToString("u", CultureInfo.InvariantCulture))).Append("</td><td>").Append(Html(entry.Action)).Append("</td><td>")
                .Append(Html(entry.Outcome)).Append("</td><td>").Append(Html(string.Join(", ", entry.Details.Select(static pair => pair.Key + "=" + pair.Value)))).Append("</td></tr>");
        }

        body.Append("</tbody></table>");
    }

    private static void Row(StringBuilder body, string label, string value) =>
        body.Append("<tr><th scope=\"row\">").Append(Html(label)).Append("</th><td>").Append(Html(value)).Append("</td></tr>");
}
