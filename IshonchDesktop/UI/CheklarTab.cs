using IshonchDesktop.Cheklar;
using IshonchDesktop.Marking;
using IshonchDesktop.Models;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace IshonchDesktop.UI;

/// <summary>
/// «Soliqdan cheklarni yuklash» bo'limi: my.soliq.uz dan fiskal modullar cheklarini oyma-oy Excelga yuklash va IKPU bo'yicha
/// sotuv jadvali (1C kirimi bilan solishtirish). Interfeys WebView2 ichida (exe ga joylangan fayllardan), C# bilan CheklarHost orqali.
/// </summary>
public sealed class CheklarTab : UserControl
{
    const string Origin = "https://ishonch.cheklar/";

    static readonly Dictionary<string, string> Files = new(StringComparer.OrdinalIgnoreCase)
    {
        ["index.html"] = "text/html; charset=utf-8",
        ["app.css"] = "text/css; charset=utf-8",
        ["app.js"] = "text/javascript; charset=utf-8",
        ["ikpu.js"] = "text/javascript; charset=utf-8",
        ["chekedit.js"] = "text/javascript; charset=utf-8",
    };

    readonly WebView2 view = new() { Dock = DockStyle.Fill };
    CheklarHost? host;
    PageChannel? channel;

    public CheklarTab()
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
            await view.EnsureCoreWebView2Async(await WebTab.GetEnvironmentAsync("cheklar"));
        }
        catch (Exception e)
        {
            Log.Error("CheklarTab.Init", e);
            MessageBox.Show(this, "WebView2 ishga tushmadi: " + e.Message, AppInfo.DisplayName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }

        var core = view.CoreWebView2;
        core.Settings.AreDevToolsEnabled = true;
        core.Settings.IsZoomControlEnabled = true;
        view.ZoomFactor = ZoomStore.Get("cheklar");
        view.ZoomFactorChanged += (_, _) => ZoomStore.Set("cheklar", view.ZoomFactor);

        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += Serve;
        // Interfeys faqat o'z sahifasida qoladi, boshqa manzilga o'tmaydi va yangi oyna ochmaydi
        core.NavigationStarting += (_, e) => { if (!e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) e.Cancel = true; };
        core.NewWindowRequested += (_, e) => e.Handled = true;

        host = new CheklarHost(this);
        channel = new PageChannel(core, Origin) { Rpc = host.HandleAsync };
        core.Navigate(Origin + "index.html");
    }

    void Serve(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var name = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        if (name.Length == 0) name = "index.html";
        if (!Files.TryGetValue(name, out var type)) return;
        var bytes = MkResources.Bytes("cheklar/" + name);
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
