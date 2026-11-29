using System.Reflection;
using IshonchDesktop.Models;
using IshonchDesktop.Shell;
using Photino.NET;

namespace IshonchMac;

static class Program
{
    const string Origin = "app://localhost/";

    [STAThread]
    static void Main(string[] args)
    {
        // AI ilovasi (Claude Desktop) uchun MCP relay: oyna ochilmaydi
        if (args.Contains("--mcp", StringComparer.OrdinalIgnoreCase))
        {
            Environment.ExitCode = McpPipe.RelayAsync().GetAwaiter().GetResult();
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) Log.Error("Kutilmagan xato", ex); };
        var settings = Settings.Load();
        var store = new BaseStore();
        store.Load();

        using var thread = new ServiceThread();
        PhotinoWindow? window = null;
        void Send(string json)
        {
            var w = window;
            if (w is null) return;
            try { w.Invoke(() => w.SendWebMessage(json)); }
            catch (Exception e) { Log.Error("Oynaga yuborish", e); }
        }

        var service = new MacShell(store, settings, thread, Send);
        window = new PhotinoWindow()
            .SetLogVerbosity(0)
            .SetTitle(AppInfo.DisplayName)
            .SetUseOsDefaultSize(false)
            .SetSize(1360, 860)
            .SetMinSize(1024, 640)
            .Center()
            .SetResizable(true)
            .SetContextMenuEnabled(false)
            .SetDevToolsEnabled(Environment.GetEnvironmentVariable("ISHONCH_DEBUG") is { Length: > 0 })
            .RegisterCustomSchemeHandler("app", (object sender, string scheme, string url, out string contentType) =>
            {
                var path = new Uri(url).AbsolutePath.TrimStart('/');
                if (path.Length == 0) path = "index.html";
                contentType = ContentType(path);
                return Resource(path) is { } bytes ? new MemoryStream(bytes) : null;
            })
            .RegisterWebMessageReceivedHandler((sender, message) =>
            {
                // Buyruqlar xizmat oqimida (1C ulanishlari va h.k. bitta oqimda)
                thread.Post(async _ =>
                {
                    var reply = await ShellProtocol.HandleAsync(message, service, ex => Log.Error("Buyruq", ex));
                    if (reply is not null) Send(reply);
                }, null);
            })
            .Load(new Uri(Origin + "index.html"));

        thread.Post(_ => service.Start(), null);
        Log.Write($"Ishonch {AppInfo.Text} (macOS) ishga tushdi");
        window.WaitForClose();
        thread.Send(_ => service.Dispose(), null);
    }

    static byte[]? Resource(string path)
    {
        if (path.Contains("..")) return null;
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("shell/" + path);
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html",
        ".js" => "text/javascript",
        ".css" => "text/css",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".json" => "application/json",
        _ => "application/octet-stream",
    };
}
