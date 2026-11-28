using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using IshonchCore.OneC;
using IshonchCore.Reports;
using IshonchDesktop.Models;
using IshonchDesktop.UI;
using IshonchDesktop.Update;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace IshonchDesktop.Shell;

/// <summary>
/// Bosh sahifa — yangi interfeys (shell-ui, React). Exe ichiga joylangan sahifa WebView2 da ochiladi va
/// <see cref="ShellProtocol"/> orqali gaplashadi. Tashqi tomonga eski HomeControl dagi hodisalarni chiqaradi,
/// shuning uchun MainForm dagi tab/panel ochish mantiqi o'zgarmaydi.
/// </summary>
public sealed class ShellHost : UserControl, IShellActions, IUpdateView
{
    /// <summary>Sahifa manzili: haqiqiy internetda yo'q nom, so'rovlar exe ichidagi fayllardan javob oladi.</summary>
    public const string Origin = "https://ishonch.shell/";
    const string ResourcePrefix = "shell/";

    readonly BaseStore store;
    readonly Settings settings;
    readonly WebView2 view = new() { Dock = DockStyle.Fill };
    CoreWebView2? core;
    int? selectedId;
    double zoom = 1.0;
    UpdateDto update = new(false, null);

    public event Action<BaseEntry>? OpenOneC;
    public event Action<BaseEntry?>? OpenSoliq;
    public event Action<BaseEntry>? OpenMarking;
    public event Action<BaseEntry>? OpenUnmarked;
    public event Action<BaseEntry>? Open4790;
    public event Action? OpenBatchDebtor;
    public event Action<BaseEntry>? OpenDebtor;
    public event Action<BaseEntry>? OpenDoverennost;
    public event Action? OpenUnsellable;
    public event Action<BaseEntry?>? OpenMarkCheck;
    public event Action? OpenElektr;
    public event Action? OpenSolishtiruv;
    public event Action? OpenCrm;
    /// <summary>Yordam bo'limidagi amal (<see cref="ShellProtocol.HelpActions"/>).</summary>
    public event Action<string>? HelpAction;
    public event Action? CheckUpdatesClicked;
    public event Action? InstallUpdateClicked;
    public event Action<BaseEntry>? SelectionChanged;
    public event Action<double>? ZoomChanged;

    public ShellHost(BaseStore store, Settings settings)
    {
        this.store = store;
        this.settings = settings;
        Dock = DockStyle.Fill;
        // Sahifa yuklanguncha oq chaqnamasin: interfeysning fon rangi
        view.DefaultBackgroundColor = Color.FromArgb(248, 250, 252);
        Controls.Add(view);
        HandleCreated += async (_, _) => await InitAsync();
    }

    public double Zoom => zoom;

    // ---- WebView2 ------------------------------------------------------------------------------

    async Task InitAsync()
    {
        try
        {
            await view.EnsureCoreWebView2Async(await WebTab.GetEnvironmentAsync("shell"));
        }
        catch (Exception e)
        {
            Log.Error("Shell WebView2", e);
            ShowFallback("Interfeysni ochib bo'lmadi: Microsoft Edge WebView2 Runtime o'rnatilganini tekshiring.\n\n" + e.Message);
            return;
        }

        core = view.CoreWebView2;
        var s = core.Settings;
        s.AreDevToolsEnabled = Environment.GetEnvironmentVariable("ISHONCH_DEBUG_PORT") is { Length: > 0 };
        s.AreDefaultContextMenusEnabled = false;
        s.IsStatusBarEnabled = false;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        s.IsZoomControlEnabled = true;
        // Brauzerning o'z tugmalari (Ctrl+P — chop etish, Ctrl+F, F5…) o'chiq: Ctrl+P — bazani qadash.
        // Oyna tugmalari (Ctrl+W, Ctrl+Tab, Ctrl+T) baribir MainForm.ProcessCmdKey ga yetib boradi.
        s.AreBrowserAcceleratorKeysEnabled = false;

        view.ZoomFactor = zoom;
        view.ZoomFactorChanged += (_, _) =>
        {
            zoom = view.ZoomFactor;
            ZoomChanged?.Invoke(zoom);
        };

        core.AddWebResourceRequestedFilter(Origin + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += OnResource;
        core.WebMessageReceived += OnMessage;
        // Sahifa faqat o'z manzilida qoladi; tashqi havolalar oddiy brauzerda ochiladi
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
            e.Cancel = true;
            OpenExternal(e.Uri);
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        };
        core.ProcessFailed += (_, e) => Log.Write("Shell WebView2 jarayoni to'xtadi: " + e.ProcessFailedKind);
        core.Navigate(Origin + "index.html");
    }

    void OnResource(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        if (core is null) return;
        var path = new Uri(e.Request.Uri).AbsolutePath.TrimStart('/');
        if (path.Length == 0) path = "index.html";
        var bytes = Resource(path);
        e.Response = bytes is null
            ? core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "")
            : core.Environment.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
                $"Content-Type: {ContentType(path)}\r\nCache-Control: no-store");
    }

    static byte[]? Resource(string path)
    {
        if (path.Contains("..")) return null;
        var asm = Assembly.GetExecutingAssembly();
        // Windows da MSBuild papka ajratgichini "\" yozadi: ikkalasi ham sinab ko'riladi
        using var s = asm.GetManifestResourceStream(ResourcePrefix + path)
            ?? asm.GetManifestResourceStream(ResourcePrefix + path.Replace('/', '\\'));
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    static string ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".json" => "application/json",
        _ => "application/octet-stream",
    };

    async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        // Faqat o'zimizning sahifadan
        if (core is null || !e.Source.StartsWith(Origin, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            var reply = await ShellProtocol.HandleAsync(e.WebMessageAsJson, this, ex => Log.Error("Shell buyrug'i", ex));
            if (reply is not null && core is not null && !IsDisposed) core.PostWebMessageAsJson(reply);
        }
        catch (Exception ex)
        {
            Log.Error("Shell javobi", ex);
        }
    }

    void Post(string name, object? data)
    {
        try { core?.PostWebMessageAsJson(ShellProtocol.Event(name, data)); }
        catch (Exception e) { Log.Error("Shell hodisasi " + name, e); }
    }

    void PushState() => Post("state.changed", GetState());

    void ShowFallback(string text)
    {
        Controls.Clear();
        Controls.Add(new Label
        {
            Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Segoe UI", 11f), Padding = new Padding(40),
        });
    }

    static void OpenExternal(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception e) { Log.Error("Tashqi havola", e); }
    }

    // ---- MainForm uchun (eski HomeControl bilan bir xil) ----------------------------------------

    public void Select(int id)
    {
        if (store.Bases.All(b => b.Id != id)) return;
        selectedId = id;
        Post("base.selected", new { id });
    }

    /// <summary>Bosh sahifa masshtabi (0.7–2.0).</summary>
    public void SetZoom(double z)
    {
        z = Math.Round(Math.Clamp(z, 0.7, 2.0), 2);
        if (Math.Abs(z - zoom) < 0.001) return;
        ApplyZoom(z);
        ZoomChanged?.Invoke(zoom);
    }

    public void ApplyZoom(double z)
    {
        zoom = Math.Clamp(z, 0.7, 2.0);
        if (core is not null) view.ZoomFactor = zoom;
    }

    // ---- IUpdateView ---------------------------------------------------------------------------

    public void ShowUpdateBanner(string? text)
    {
        update = update with { Banner = text };
        Post("update.status", update);
    }

    public void SetCheckingUpdates(bool busy)
    {
        update = update with { Checking = busy };
        Post("update.status", update);
    }

    // ---- IShellActions -------------------------------------------------------------------------

    public ShellStateDto GetState()
    {
        var pins = settings.PinnedBases;
        return new ShellStateDto(
            new AppDto(AppInfo.DisplayName, AppInfo.Text, AppInfo.SupportPhone, AppInfo.SupportTelegram, Paths.AppData),
            store.Bases.Select(b => ShellProtocol.ToDto(b, pins)).ToList(),
            selectedId is int id && store.Bases.Any(b => b.Id == id) ? id : null,
            update);
    }

    public BaseEntry? FindBase(int id) => store.Bases.FirstOrDefault(b => b.Id == id);

    public void SelectBase(BaseEntry b)
    {
        selectedId = b.Id;
        SelectionChanged?.Invoke(b);
    }

    public void SetPinned(BaseEntry b, bool pinned)
    {
        settings.SetPinned(b, pinned);
        settings.Save();
        PushState();
    }

    public void OpenForBase(BaseEntry b, string action)
    {
        selectedId = b.Id;
        switch (action)
        {
            case "oneC": OpenOneC?.Invoke(b); break;
            case "soliq": OpenSoliq?.Invoke(b); break;
            case "marking": OpenMarking?.Invoke(b); break;
            case "unmarked": OpenUnmarked?.Invoke(b); break;
            case "doverennost": OpenDoverennost?.Invoke(b); break;
            case "debtor": OpenDebtor?.Invoke(b); break;
            case "u4790": Open4790?.Invoke(b); break;
            case "markCheck": OpenMarkCheck?.Invoke(b); break;
        }
    }

    public void OpenApp(string target)
    {
        switch (target)
        {
            case "soliq": OpenSoliq?.Invoke(null); break;
            case "markCheck": OpenMarkCheck?.Invoke(null); break;
            case "batchDebtor": OpenBatchDebtor?.Invoke(); break;
            case "unsellable": OpenUnsellable?.Invoke(); break;
            case "elektr": OpenElektr?.Invoke(); break;
            case "solishtiruv": OpenSolishtiruv?.Invoke(); break;
            case "crm": OpenCrm?.Invoke(); break;
        }
    }

    public void ReloadBases()
    {
        store.Load();
        PushState();
    }

    public void OpenBasesFile() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("notepad.exe", $"\"{Paths.BasesFile}\"") { UseShellExecute = true });

    public void CheckUpdates() => CheckUpdatesClicked?.Invoke();

    public void InstallUpdate() => InstallUpdateClicked?.Invoke();

    public void Help(string action) => HelpAction?.Invoke(action);

    public void Copy(string text) => Clipboard.SetText(text);

    // ---- 1C (OData) va hisobotlar ----------------------------------------------------------------

    static readonly byte[] Entropy = "Ishonch.OneC.v1"u8.ToArray();

    /// <summary>«Eslab qolinmagan» parollar — faqat dastur yopilguncha xotirada.</summary>
    readonly Dictionary<string, string> sessionPasswords = new();
    /// <summary>Har baza uchun bitta klient (login/parol o'zgarsa yangilanadi).</summary>
    readonly Dictionary<string, (string Sig, ODataClient Client, AccountingReports Reports)> clients = new();

    OneCPrefs? Prefs(BaseEntry b) => settings.OneCByBase.TryGetValue(b.ProfileKey, out var p) ? p : null;

    string? Password(BaseEntry b)
    {
        if (sessionPasswords.TryGetValue(b.ProfileKey, out var s)) return s;
        if (Prefs(b)?.PasswordProtected is not { Length: > 0 } enc) return null;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(enc), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return null; } // boshqa foydalanuvchida shifrlangan
    }

    public OneCInfoDto GetOneC(BaseEntry b)
    {
        string url;
        try { url = new OneCConnection(b.Url, "", "").ODataRoot.ToString(); }
        catch (OneCException e) { url = e.Message; }
        var p = Prefs(b);
        return new OneCInfoDto(url, p?.User ?? "", Password(b) is not null, p?.PasswordProtected is not null, CanRemember: true);
    }

    public void SaveOneC(BaseEntry b, string user, string? password, bool remember)
    {
        var p = Prefs(b) ?? (settings.OneCByBase[b.ProfileKey] = new OneCPrefs());
        p.User = user;
        if (password is not null) sessionPasswords[b.ProfileKey] = password;
        var current = Password(b);
        p.PasswordProtected = remember && current is not null
            ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(current), Entropy, DataProtectionScope.CurrentUser))
            : null;
        settings.Save();
        DropClient(b);
    }

    void DropClient(BaseEntry b)
    {
        if (clients.Remove(b.ProfileKey, out var c)) c.Client.Dispose();
    }

    AccountingReports Reports(BaseEntry b)
    {
        var user = Prefs(b)?.User ?? "";
        var password = Password(b);
        if (user.Length == 0 || password is null)
            throw new ShellException("Bu baza uchun 1C login va parol kiritilmagan (Hisobotlar → «1C ulanish»).");
        var sig = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(b.Url + "\n" + user + "\n" + password)));
        if (clients.TryGetValue(b.ProfileKey, out var c) && c.Sig == sig) return c.Reports;
        DropClient(b);
        var client = new ODataClient(new OneCConnection(b.Url, user, password), timeout: TimeSpan.FromMinutes(3));
        var reports = new AccountingReports(client);
        clients[b.ProfileKey] = (sig, client, reports);
        return reports;
    }

    public async Task<OneCTestDto> TestOneCAsync(BaseEntry b, CancellationToken ct)
    {
        var reports = Reports(b);
        AccountingSource? src = null;
        string? missing = null;
        try { src = await reports.SourceAsync(ct); }
        catch (ReportException e) { missing = e.Message; }
        // SourceAsync obyektlar ro'yxatini allaqachon olgan; sonini ko'rsatish uchun yana bir marta (kichik so'rov)
        var count = (await clients[b.ProfileKey].Client.GetEntitySetsAsync(ct)).Count;
        return src is not null
            ? new OneCTestDto(true, $"Ulandi. Nashr qilingan obyektlar: {count}. Hisobotlar uchun: {src.Register}.", count)
            : new OneCTestDto(false, $"Ulandi ({count} ta obyekt), lekin {missing}", count);
    }

    public async Task<ReportTable> RunReportAsync(BaseEntry b, string kind, Period period, CancellationToken ct)
    {
        var r = Reports(b);
        var started = DateTime.Now;
        var table = kind switch
        {
            "trialBalance" => await r.TrialBalanceAsync(period, ct),
            "cash" => await r.DailyCashAsync(period, bank: false, ct),
            "bank" => await r.DailyCashAsync(period, bank: true, ct),
            "debts" => await r.DebtsAsync(period.To, ct),
            _ => throw new ShellException("Noma'lum hisobot: " + kind),
        };
        Log.Write($"Hisobot {kind} {b.Db} {period}: {table.Rows.Count} qator, {(DateTime.Now - started).TotalSeconds:0.0} s");
        return table;
    }
}
