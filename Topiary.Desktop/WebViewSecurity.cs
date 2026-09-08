using System.Diagnostics.CodeAnalysis;

namespace Topiary.Desktop;

/// <summary>
/// The trust boundary between the host and the page it hosts.
///
/// <para>The host can start scans, read directories and open Explorer windows, so
/// it must only ever act on messages that came from Topiary's own bundled UI.
/// Everything here is deliberately a pure function so the rules are unit-tested
/// rather than asserted in a comment.</para>
/// </summary>
internal static class WebViewSecurity
{
    /// <summary>Virtual host the bundled UI folder is mapped to.</summary>
    public const string VirtualHost = "app.topiary.local";

    /// <summary>Virtual host used only for the "UI not built" placeholder page.</summary>
    public const string FallbackHost = "topiary-fallback.local";

    public static string AppOrigin => $"https://{VirtualHost}";

    /// <summary>
    /// True when a web message may be acted upon. Anything that is not the bundled
    /// UI — a redirected frame, an injected iframe, an unexpected scheme — is data
    /// from an untrusted source and is dropped.
    /// </summary>
    public static bool IsTrustedMessageSource([NotNullWhen(true)] string? sourceUri) =>
        HasHost(sourceUri, VirtualHost);

    /// <summary>
    /// True when the WebView may navigate to this URI. The app is a local document,
    /// not a browser: it never has a reason to leave its own origin, and blocking
    /// that is what stops a compromised page from reaching the network with the
    /// host's identity or from loading remote script into the trusted origin.
    /// </summary>
    public static bool IsAllowedNavigation([NotNullWhen(true)] string? uri) =>
        HasHost(uri, VirtualHost) || HasHost(uri, FallbackHost) || IsInertScheme(uri);

    private static bool HasHost(string? uri, string host)
    {
        if (string.IsNullOrWhiteSpace(uri))
            return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed))
            return false;
        return parsed.Scheme == Uri.UriSchemeHttps
               && string.Equals(parsed.Host, host, StringComparison.OrdinalIgnoreCase)
               && parsed.IsDefaultPort;
    }

    /// <summary>
    /// about:blank and the like are produced by the control itself during start-up
    /// and carry no content of their own.
    /// </summary>
    private static bool IsInertScheme(string? uri) =>
        string.IsNullOrEmpty(uri) ||
        uri.Equals("about:blank", StringComparison.OrdinalIgnoreCase);
}
