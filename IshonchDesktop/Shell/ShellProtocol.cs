using System.Globalization;
using System.Text.Json;
using IshonchCore.Reports;
using IshonchDesktop.Models;

namespace IshonchDesktop.Shell;

// Yangi interfeys (shell-ui, WebView2 ichida) bilan aloqa protokoli. WinForms va WebView2 ga bog'liq emas —
// tests/ShellTests da istalgan OS da tekshiriladi. TypeScript tomoni: shell-ui/src/lib/types.ts.
//
// Sahifa → C#:  {"id": 7, "method": "base.open", "args": {"id": 12, "action": "marking"}}
// C# → sahifa:  {"id": 7, "ok": true, "result": null}   yoki   {"id": 7, "ok": false, "error": "…"}
// C# hodisasi:  {"event": "state.changed", "data": {…}}

public sealed record BaseDto(int Id, int? No, string Firm, string Inn, string Accountant, string Db, string Server,
    string Sector, string Url, int? PinOrder);

public sealed record AppDto(string Name, string Version, string SupportPhone, string SupportTelegram, string DataFolder);

public sealed record UpdateDto(bool Checking, string? Banner);

public sealed record ShellStateDto(AppDto App, IReadOnlyList<BaseDto> Bases, int? SelectedId, UpdateDto Update);

/// <summary>Bazaning 1C (OData) ulanishi: parolning o'zi hech qachon sahifaga yuborilmaydi.</summary>
public sealed record OneCInfoDto(string ODataUrl, string User, bool HasPassword, bool Remembered, bool CanRemember);

public sealed record OneCTestDto(bool Ok, string Message, int Objects);

/// <summary>Interfeys so'raydigan ishlar. ShellHost ularni MainForm dagi mavjud Open… metodlariga va IshonchCore ga uzatadi.</summary>
public interface IShellActions
{
    ShellStateDto GetState();
    BaseEntry? FindBase(int id);
    void SelectBase(BaseEntry b);
    void SetPinned(BaseEntry b, bool pinned);
    /// <summary>action — <see cref="ShellProtocol.BaseActions"/> dan biri (tekshirilgan).</summary>
    void OpenForBase(BaseEntry b, string action);
    /// <summary>target — <see cref="ShellProtocol.AppTargets"/> dan biri (tekshirilgan).</summary>
    void OpenApp(string target);
    void ReloadBases();
    void OpenBasesFile();
    void CheckUpdates();
    void InstallUpdate();
    /// <summary>action — <see cref="ShellProtocol.HelpActions"/> dan biri (tekshirilgan).</summary>
    void Help(string action);
    void Copy(string text);

    OneCInfoDto GetOneC(BaseEntry b);
    /// <summary>password null — o'zgarmaydi (faqat login yoki «eslab qolish» o'zgaradi).</summary>
    void SaveOneC(BaseEntry b, string user, string? password, bool remember);
    Task<OneCTestDto> TestOneCAsync(BaseEntry b, CancellationToken ct);
    /// <summary>kind — <see cref="ShellProtocol.ReportKinds"/> dan biri; davr tekshirilgan.</summary>
    Task<ReportTable> RunReportAsync(BaseEntry b, string kind, Period period, CancellationToken ct);
}

public static class ShellProtocol
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Tanlangan baza bilan ochiladigan bo'limlar.</summary>
    public static readonly IReadOnlySet<string> BaseActions = new HashSet<string>(StringComparer.Ordinal)
        { "oneC", "soliq", "marking", "unmarked", "doverennost", "debtor", "u4790", "markCheck" };

    /// <summary>Bazaga bog'liq bo'lmagan bo'limlar ("soliq" va "markCheck" — umumiy, firmasiz).</summary>
    public static readonly IReadOnlySet<string> AppTargets = new HashSet<string>(StringComparer.Ordinal)
        { "soliq", "markCheck", "batchDebtor", "unsellable", "elektr", "solishtiruv", "crm" };

    public static readonly IReadOnlySet<string> HelpActions = new HashSet<string>(StringComparer.Ordinal)
        { "copyPhone", "telegram", "problemLog", "dataFolder", "updateSettings", "about" };

    /// <summary>Hisobot turlari (IshonchCore.Reports.AccountingReports).</summary>
    public static readonly IReadOnlySet<string> ReportKinds = new HashSet<string>(StringComparer.Ordinal)
        { "trialBalance", "cash", "bank", "debts" };

    /// <summary>Buferga nusxalanadigan matnning eng katta uzunligi (hisobot jadvali ham sig'sin).</summary>
    public const int MaxCopyLength = 2_000_000;

    public const int MaxLoginLength = 200;

    public static BaseDto ToDto(BaseEntry b, IReadOnlyList<string> pinnedKeys)
    {
        var pin = IndexOf(pinnedKeys, b.ProfileKey);
        return new BaseDto(b.Id, b.No, b.Firm, b.Inn, b.Accountant, b.Db, b.Server, b.Sector, b.Url, pin < 0 ? null : pin);
    }

    static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return -1;
    }

    /// <summary>C# dan sahifaga hodisa.</summary>
    public static string Event(string name, object? data) =>
        JsonSerializer.Serialize(new { @event = name, data }, Json);

    /// <summary>
    /// Sahifadan kelgan bitta xabarni bajaradi va javob JSON ini qaytaradi. So'rov bo'lmasa (id yoki method yo'q) — null.
    /// Amal ichidagi xato javobga matn sifatida qaytadi, dasturni yiqitmaydi.
    /// </summary>
    public static async Task<string?> HandleAsync(string messageJson, IShellActions actions, Action<Exception>? onError = null,
        CancellationToken ct = default)
    {
        int id;
        string method;
        JsonElement args;
        try
        {
            using var doc = JsonDocument.Parse(messageJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("id", out var idEl) || idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt32(out id)
                || !root.TryGetProperty("method", out var mEl) || mEl.ValueKind != JsonValueKind.String)
                return null;
            method = mEl.GetString()!;
            args = root.TryGetProperty("args", out var a) && a.ValueKind == JsonValueKind.Object ? a.Clone() : default;
        }
        catch (JsonException)
        {
            return null;
        }

        try
        {
            var result = await DispatchAsync(method, args, actions, ct);
            return JsonSerializer.Serialize(new { id, ok = true, result }, Json);
        }
        catch (Exception e) when (e is ShellException or ReportException or IshonchCore.OneC.OneCException)
        {
            // Kutilgan xato (noto'g'ri so'rov, 1C javobi): foydalanuvchiga matn sifatida
            return JsonSerializer.Serialize(new { id, ok = false, error = e.Message }, Json);
        }
        catch (Exception e)
        {
            onError?.Invoke(e);
            return JsonSerializer.Serialize(new { id, ok = false, error = "Bajarib bo'lmadi: " + e.Message }, Json);
        }
    }

    static async Task<object?> DispatchAsync(string method, JsonElement args, IShellActions a, CancellationToken ct)
    {
        switch (method)
        {
            case "state.get":
                return a.GetState();
            case "base.select":
                a.SelectBase(Base(args, a));
                return null;
            case "base.pin":
                a.SetPinned(Base(args, a), Bool(args, "pinned"));
                return null;
            case "base.open":
                a.OpenForBase(Base(args, a), OneOf(args, "action", BaseActions));
                return null;
            case "app.open":
                a.OpenApp(OneOf(args, "target", AppTargets));
                return null;
            case "bases.reload":
                a.ReloadBases();
                return null;
            case "bases.openFile":
                a.OpenBasesFile();
                return null;
            case "update.check":
                a.CheckUpdates();
                return null;
            case "update.install":
                a.InstallUpdate();
                return null;
            case "help.run":
                a.Help(OneOf(args, "action", HelpActions));
                return null;
            case "clipboard.copy":
                var text = Str(args, "text");
                if (text.Length == 0) throw new ShellException("Nusxalash uchun matn bo'sh.");
                if (text.Length > MaxCopyLength) throw new ShellException("Matn juda uzun.");
                a.Copy(text);
                return null;

            case "onec.get":
                return a.GetOneC(Base(args, a));
            case "onec.save":
            {
                var b = Base(args, a);
                var user = Str(args, "user").Trim();
                if (user.Length == 0) throw new ShellException("1C foydalanuvchi nomini kiriting.");
                if (user.Length > MaxLoginLength) throw new ShellException("Foydalanuvchi nomi juda uzun.");
                var password = args.ValueKind == JsonValueKind.Object && args.TryGetProperty("password", out var p) && p.ValueKind == JsonValueKind.String
                    ? p.GetString()
                    : null;
                if (password is { Length: > MaxLoginLength }) throw new ShellException("Parol juda uzun.");
                a.SaveOneC(b, user, password, Bool(args, "remember"));
                return null;
            }
            case "onec.test":
                return await a.TestOneCAsync(Base(args, a), ct);
            case "report.run":
            {
                var b = Base(args, a);
                var kind = OneOf(args, "kind", ReportKinds);
                var period = new Period(Date(args, "from"), Date(args, "to"));
                period.Validate();
                return await a.RunReportAsync(b, kind, period, ct);
            }
            default:
                throw new ShellException($"Noma'lum buyruq: {method}");
        }
    }

    static BaseEntry Base(JsonElement args, IShellActions a)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("id", out var el)
            || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var id))
            throw new ShellException("Baza ko'rsatilmagan.");
        return a.FindBase(id) ?? throw new ShellException("Baza topilmadi — ro'yxatni qayta yuklang.");
    }

    static string Str(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? ""
            : "";

    static bool Bool(JsonElement args, string name) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.True;

    static DateOnly Date(JsonElement args, string name) =>
        DateOnly.TryParseExact(Str(args, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : throw new ShellException("Sana noto'g'ri (kutilgan: YYYY-MM-DD).");

    static string OneOf(JsonElement args, string name, IReadOnlySet<string> allowed)
    {
        var v = Str(args, name);
        return allowed.Contains(v) ? v : throw new ShellException($"Noma'lum amal: {v}");
    }
}

/// <summary>Foydalanuvchiga ko'rsatiladigan kutilgan xato (noto'g'ri so'rov, topilmagan baza).</summary>
public sealed class ShellException(string message) : Exception(message);
