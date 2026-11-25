using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace DesktopAgent.Common.Navigation;

internal static class LocalWebSurface
{
    internal static bool IsTrusted(string source, string host, string? path = null) =>
        Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
        uri.Host == host && uri.IsDefaultPort && (path is null || uri.AbsolutePath == path);

    internal static async Task<CoreWebView2?> InitializeAsync(WebView2CompositionControl web, string profile,
        TimeSpan timeout, Func<bool> closed)
    {
        var environment = await CoreWebView2Environment.CreateAsync(null, profile).WaitAsync(timeout);
        if (closed()) return null;
        await web.EnsureCoreWebView2Async(environment).WaitAsync(timeout);
        return closed() ? null : web.CoreWebView2;
    }

    internal static void Configure(CoreWebView2 core, string host, Func<string, bool> trusted,
        bool disableZoom)
    {
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        if (disableZoom) core.Settings.IsZoomControlEnabled = false;
        core.PermissionRequested += (_, e) => e.State = CoreWebView2PermissionState.Deny;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.NavigationStarting += (_, e) => { if (!trusted(e.Uri)) e.Cancel = true; };
        core.SetVirtualHostNameToFolderMapping(host, Path.Combine(AppContext.BaseDirectory, "WebUI"),
            CoreWebView2HostResourceAccessKind.DenyCors);
    }
}
