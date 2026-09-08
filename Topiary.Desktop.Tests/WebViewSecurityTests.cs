namespace Topiary.Desktop.Tests;

/// <summary>
/// The host acts on messages from the page: it starts scans, reads directories
/// and opens Explorer windows. If a page other than Topiary's own bundled UI can
/// reach that channel — or if the WebView can be steered somewhere else — those
/// capabilities become someone else's. These rules are the whole boundary, so
/// they are tested rather than trusted.
/// </summary>
public class WebViewSecurityTests
{
    [Fact]
    public void TrustedOrigin_IsTheBundledUi()
    {
        Assert.True(WebViewSecurity.IsTrustedMessageSource("https://app.topiary.local/index.html"));
        Assert.True(WebViewSecurity.IsTrustedMessageSource("https://APP.TOPIARY.LOCAL/index.html"));
        Assert.True(WebViewSecurity.IsTrustedMessageSource("https://app.topiary.local/assets/index-abc.js"));
    }

    [Theory]
    [InlineData("https://evil.example.com/")]
    [InlineData("http://app.topiary.local/index.html")]              // downgraded scheme
    [InlineData("https://app.topiary.local.evil.com/")]              // suffix confusion
    [InlineData("https://evil.com/?x=https://app.topiary.local")]    // the origin is evil.com
    [InlineData("https://app.topiary.local:8443/index.html")]        // a different port is a different origin
    [InlineData("file:///C:/Windows/System32/index.html")]
    [InlineData("about:blank")]
    [InlineData("")]
    [InlineData(null)]
    public void MessagesFromAnywhereElse_AreNotTrusted(string? source)
    {
        Assert.False(WebViewSecurity.IsTrustedMessageSource(source));
    }

    [Fact]
    public void NavigationStaysInsideTheApp()
    {
        Assert.True(WebViewSecurity.IsAllowedNavigation("https://app.topiary.local/index.html"));
        Assert.True(WebViewSecurity.IsAllowedNavigation("https://topiary-fallback.local/index.html"));

        // The control itself produces about:blank while starting up.
        Assert.True(WebViewSecurity.IsAllowedNavigation("about:blank"));
    }

    [Theory]
    [InlineData("https://platform.openai.com/api-keys")]
    [InlineData("https://api.openai.com/v1/responses")]
    [InlineData("http://localhost:5173/")]
    [InlineData("file:///C:/Users/Someone/Desktop/payload.html")]
    [InlineData("javascript:alert(1)")]
    [InlineData("data:text/html,<script>fetch('https://evil.example')</script>")]
    public void NavigationAnywhereElseIsRefused(string uri)
    {
        // Even benign destinations are refused: the app has no reason to browse, and
        // an allowlist of "safe" sites is a bigger surface than no navigation at all.
        Assert.False(WebViewSecurity.IsAllowedNavigation(uri));
    }

    [Fact]
    public void AppOriginMatchesTheVirtualHostMapping()
    {
        Assert.Equal("https://app.topiary.local", WebViewSecurity.AppOrigin);
        Assert.True(WebViewSecurity.IsTrustedMessageSource(WebViewSecurity.AppOrigin + "/index.html"));
    }
}
