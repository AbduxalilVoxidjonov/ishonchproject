using System.Text.Json;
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

/// <summary>Interfeys so'raydigan ishlar. ShellHost ularni MainForm dagi mavjud Open… metodlariga uzatadi.</summary>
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

    /// <summary>Buferga nusxalanadigan matnning eng katta uzunligi (sahifa xato bilan katta matn yubormasin).</summary>
    public const int MaxCopyLength = 10_000;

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
    public static string? Handle(string messageJson, IShellActions actions, Action<Exception>? onError = null)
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
            var result = Dispatch(method, args, actions);
            return JsonSerializer.Serialize(new { id, ok = true, result }, Json);
        }
        catch (ShellException e)
        {
            return JsonSerializer.Serialize(new { id, ok = false, error = e.Message }, Json);
        }
        catch (Exception e)
        {
            onError?.Invoke(e);
            return JsonSerializer.Serialize(new { id, ok = false, error = "Bajarib bo'lmadi: " + e.Message }, Json);
        }
    }

    static object? Dispatch(string method, JsonElement args, IShellActions a)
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

    static string OneOf(JsonElement args, string name, IReadOnlySet<string> allowed)
    {
        var v = Str(args, name);
        return allowed.Contains(v) ? v : throw new ShellException($"Noma'lum amal: {v}");
    }
}

/// <summary>Foydalanuvchiga ko'rsatiladigan kutilgan xato (noto'g'ri so'rov, topilmagan baza).</summary>
public sealed class ShellException(string message) : Exception(message);
