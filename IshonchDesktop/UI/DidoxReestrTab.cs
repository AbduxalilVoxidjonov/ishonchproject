using IshonchDesktop.Didox;
using IshonchDesktop.Marking;
using IshonchDesktop.Models;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace IshonchDesktop.UI;

/// <summary>
/// «Didoxdan reestrni yuklash» bo'limi: tanlangan firmalar uchun Didox reestri (kiruvchi/chiquvchi) va fakturalarni Excelga yuklash.
/// Interfeys WebView2 ichida (exe ga joylangan fayllardan), C# bilan DidoxReestrHost orqali.
/// </summary>
public sealed class DidoxReestrTab : UserControl
{
    const string Origin = "https://ishonch.didox/";

    static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["app.css"] = "text/css; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
    };

    readonly WebView2 view = new() { Dock = DockStyle.Fill };
    DidoxReestrHost? host;
    PageChannel? channel;

    public DidoxReestrTab()
    {
        Dock = DockStyle.Fill;
        Controls.Add(view);
        Load += async (_, _) => await InitAsync();
    }

    async Task InitAsync()
    {
        try
        {
            _ = Handle;
            await view.EnsureCoreWebView2Async(await WebTab.GetEnvironmentAsync("didox-reestr"));
        }
        catch (Exception e)
        {
            Log.Error("DidoxReestrTab.Init", e);
            MessageBox.Show(this, "WebView2 ishga tushmadi: " + e.Message, AppInfo.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        view.ZoomFactor = ZoomStore.Get("didox-reestr");
        view.ZoomFactorChanged += (_, _) => ZoomStore.Set("didox-reestr", view.ZoomFactor);

        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += Serve;
        // Interfeys faqat o'z sahifasida qoladi, boshqa manzilga o'tmaydi va yangi oyna ochmaydi
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;

        host = new DidoxReestrHost(this);
        channel = new PageChannel(core, Origin) { Rpc = host.HandleAsync };
        core.Navigate(Origin + "index.html");
    }

    void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        if (name.Length == 0) name = "index.html";
        if (!Files.TryGetValue(name, out var type)) return;
        var bytes = MkResources.Bytes("didox/" + name);
        if (bytes is null) return;
        e.Response = view.CoreWebView2.Environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
            $"Content-Type: {type}\r\nCache-Control: no-store");
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            host?.Dispose();
            view.Dispose();
        }
        base.Dispose(disposing);
    }
}
