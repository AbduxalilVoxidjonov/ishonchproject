using System.Text.Json;
using IshonchDesktop.Models;
using IshonchDesktop.UI;
using Microsoft.Web.WebView2.Core;

namespace IshonchDesktop.Marking;

/// <summary>
/// 1C veb-mijozi kirish oynasi (#authWindow_basic_…): shu baza uchun Sozlamalarda saqlangan foydalanuvchi tanlanadi, parol
/// kiritiladi va «Войти» bosiladi. Login/parol Windows foydalanuvchisiga shifrlangan (DPAPI) joydan olinadi, jurnalga hech qachon
/// yozilmaydi. Har sahifa yuklanishida bir marta: parol noto'g'ri bo'lsa aylanib qolmaydi (foydalanuvchi o'zi kiritadi).
/// Login saqlanmagan bo'lsa hech narsa qilinmaydi.
/// </summary>
public static class OneCLogin
{
    public static void Attach(WebTab tab, Func<(string User, string Password)?> credentials) => _ = AttachAsync(tab, credentials);

    static async Task AttachAsync(WebTab tab, Func<(string User, string Password)?> credentials)
    {
        await tab.Ready;
        if (tab.Core is not { } core) return;
        core.NavigationCompleted += async (_, e) =>
        {
            if (!e.IsSuccess) return;
            try { await TryLoginAsync(core, credentials); }
            catch (Exception ex) { Log.Write("1C avtomatik kirish: " + ex.Message); }
        };
    }

    static async Task TryLoginAsync(CoreWebView2 core, Func<(string User, string Password)?> credentials)
    {
        // Kirish oynasi sahifa yuklangandan keyin chiziladi — 20 soniyagacha kutiladi; asosiy oyna chiqsa (sessiya bor) — kerak emas
        for (var i = 0; i < 40; i++)
        {
            var state = await EvalAsync(core,
                "document.querySelector('.themeBoxName') ? 'in' : (document.getElementById('authWindow_basic_password') && document.getElementById('authWindow_basic_password').getBoundingClientRect().width > 0 ? 'form' : '')");
            if (state == "in") return;
            if (state == "form") break;
            if (i == 39) return;
            await Task.Delay(500);
        }
        if (credentials() is not { User.Length: > 0, Password.Length: > 0 } c) return;
        if (await EvalAsync(core, "window.__ishLoginTried ? '1' : (window.__ishLoginTried = true, '')") == "1") return;

        await FillAsync(core, "authWindow_basic_login", c.User);
        await FillAsync(core, "authWindow_basic_password", c.Password);
        var p = await PointAsync(core, "authWindow_basic_okButton");
        if (p is { } ok) await CdpInput.ClickAsync(core, ok.X, ok.Y);
        Log.Write("1C avtomatik kirish: foydalanuvchi tanlandi va «Войти» bosildi");
    }

    /// <summary>Maydon bosiladi, eski matn tanlanib o'chiriladi va yangisi haqiqiy kiritish bilan yoziladi.</summary>
    static async Task FillAsync(CoreWebView2 core, string id, string text)
    {
        if (await PointAsync(core, id) is not { } p) return;
        await CdpInput.ClickAsync(core, p.X, p.Y);
        await CdpInput.KeyAsync(core, "a", 2);
        await CdpInput.KeyAsync(core, "Delete");
        await CdpInput.InsertAsync(core, text);
        await Task.Delay(150);
    }

    static async Task<(double X, double Y)?> PointAsync(CoreWebView2 core, string id)
    {
        var raw = await EvalAsync(core,
            $"(() => {{ const e = document.getElementById({JsonSerializer.Serialize(id)}); if (!e) return ''; const r = e.getBoundingClientRect(); " +
            "return r.width > 0 ? (r.left + r.width / 2) + ',' + (r.top + r.height / 2) : ''; })()");
        var parts = raw.Split(',');
        return parts.Length == 2 && double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var x)
               && double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var y)
            ? (x, y) : null;
    }

    static async Task<string> EvalAsync(CoreWebView2 core, string js)
    {
        var raw = await core.ExecuteScriptAsync(js);
        return raw.StartsWith('"') ? JsonSerializer.Deserialize<string>(raw) ?? "" : "";
    }
}
