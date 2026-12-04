// Copyright (c) 2026 Oluwabori Olaleye
// Licensed under the GNU Affero General Public License v3.0; see the LICENSE file
// in the repository root.
namespace Neolink.Web;

/// <summary>
/// Optional OIDC sign-in ("ui.oidc" in the config): an ADDITIONAL way into the
/// same web-UI accounts. RTSP authentication and local username/password login
/// are untouched; a successful identity-provider sign-in resolves to a Neolink
/// user and issues exactly the kind of session token a local login would.
/// Accounts are matched by the stable (issuer, subject) pair — never by email —
/// and no IdP credential or token is ever stored: users.json only records which
/// identity belongs to which account. The client secret comes from the
/// environment (<see cref="SecretEnvVar"/>), never from config.json, an API
/// response or the log.
/// </summary>
public sealed class OidcOptions
{
    /// <summary>The name of the environment variable that holds the client secret.</summary>
    public const string SecretEnvVar = "NEOLINK_OIDC_CLIENT_SECRET";

    public bool Enabled { get; init; }
    /// <summary>The identity provider's base address; /.well-known/openid-configuration is appended to it.</summary>
    public string Authority { get; init; } = "";
    public string ClientId { get; init; } = "";
    /// <summary>Shown on the "Sign in with …" button; empty = a generic label.</summary>
    public string DisplayName { get; init; } = "";
    public List<string> Scopes { get; init; } = new() { "openid", "profile", "email" };
    /// <summary>Send an unauthenticated UI page straight to the identity provider instead of showing the login screen.</summary>
    public bool AutoRedirect { get; init; }
    /// <summary>Create a local account (never admin, unless the configured claim grants it) for an unknown identity.</summary>
    public bool ProvisionUsers { get; init; }
    /// <summary>Optional claim whose value may grant admin; null = no claim-based admin, ever.</summary>
    public string? AdminClaimName { get; init; }
    public List<string> AdminClaimValues { get; init; } = new();
    /// <summary>Environment-only. Never logged, never returned by any endpoint.</summary>
    public string ClientSecret { get; init; } = "";

    /// <summary>
    /// A misconfiguration as a one-line error (it never contains the secret),
    /// or null when the settings are ready to run.
    /// </summary>
    public static string? Validate(OidcOptions o, bool demo = false)
    {
        if (demo && o.Enabled)
            return "OIDC sign-in cannot be combined with --demo: the demo is a shared throwaway showroom";
        if (!o.Enabled) return null;
        if (string.IsNullOrWhiteSpace(o.Authority))
            return "ui.oidc.authority is required when ui.oidc.enabled is true " +
                   "(the identity provider's base address, e.g. https://auth.example.com/)";
        if (!Uri.TryCreate(o.Authority.TrimEnd('/'), UriKind.Absolute, out var uri)
            || (uri.Scheme != "http" && uri.Scheme != "https"))
            return $"ui.oidc.authority '{o.Authority}' is not a valid http(s) address";
        if (uri.Scheme == Uri.UriSchemeHttp && !IsLoopbackHost(uri.Host))
            return "ui.oidc.authority must use https (http is only allowed for loopback hosts such as " +
                   "http://127.0.0.1:8080, for a local test provider)";
        if (string.IsNullOrWhiteSpace(o.ClientId))
            return "ui.oidc.client_id is required when ui.oidc.enabled is true";
        if (!o.Scopes.Any(s => string.Equals(s, "openid", StringComparison.OrdinalIgnoreCase)))
            return "ui.oidc.scopes must include \"openid\"";
        if (!string.IsNullOrWhiteSpace(o.AdminClaimName) &&
            (o.AdminClaimValues.Count == 0 || o.AdminClaimValues.Any(string.IsNullOrWhiteSpace)))
            return "ui.oidc.admin_claim.values must be one or more non-blank values when ui.oidc.admin_claim.name is set";
        if (string.IsNullOrWhiteSpace(o.ClientSecret))
            return $"the client secret is missing: set the {SecretEnvVar} environment variable " +
                   "(it is never stored in config.json)";
        return null;
    }

    /// <summary>Plain http is only ever accepted for a local test provider.</summary>
    public static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || host is "127.0.0.1" or "::1";

    /// <summary>The authority is plain http (a loopback test provider only): the protocol
    /// cookies must then follow the request scheme, or the browser rejects them.</summary>
    public static bool AuthorityUsesHttp(string authority) =>
        Uri.TryCreate(authority.TrimEnd('/'), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttp;
}
