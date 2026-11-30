using System.Globalization;
using System.Text.Json;
using IshonchCore.Reports;
using IshonchDesktop.Marking;
using IshonchDesktop.Models;
using IshonchDesktop.UI;
using Microsoft.Web.WebView2.Core;

namespace IshonchDesktop.Shell;

/// <summary>
/// «1C oynasi orqali»: shu bazaning 1C veb-oynasi tabida (buxgalter o'zi kirgan) standart ОСВ hisobotini ochadi, davrni kiritadi,
/// «Сформировать» bosadi va natijani «Сохранить → Документ HTML» orqali to'liq jadval qilib o'qiydi (fayl diskka yozilmaydi —
/// 1C bergan vaqtinchalik manzil sahifa ichida o'qiladi). Faqat o'qiydi: 1C da hech narsa yaratilmaydi va o'zgartirilmaydi.
/// Bosishlar va tugmalar DevTools orqali haqiqiy (1C sintetik hodisalarni e'tiborga olmaydi).
/// </summary>
public sealed class OneCWebReports(Control ui, Func<WebTab> getTab) : IOneCWebReports
{
    static readonly TimeSpan LoginWait = TimeSpan.FromMinutes(3);
    static readonly TimeSpan StepWait = TimeSpan.FromSeconds(30);
    static readonly TimeSpan BuildWait = TimeSpan.FromMinutes(3);

    readonly SemaphoreSlim gate = new(1, 1);

    /// <summary>WebView2 faqat UI oqimida ishlaydi — kerak bo'lsa shu oqimga o'tkaziladi.</summary>
    public Task<IReadOnlyList<WebReportRow>> TrialBalanceAsync(Period period, CancellationToken ct)
    {
        if (!ui.InvokeRequired) return TrialBalanceOnUiAsync(period, ct);
        var tcs = new TaskCompletionSource<IReadOnlyList<WebReportRow>>(TaskCreationOptions.RunContinuationsAsynchronously);
        ui.BeginInvoke(async () =>
        {
            try { tcs.SetResult(await TrialBalanceOnUiAsync(period, ct)); }
            catch (Exception e) { tcs.SetException(e); }
        });
        return tcs.Task;
    }

    async Task<IReadOnlyList<WebReportRow>> TrialBalanceOnUiAsync(Period period, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var tab = getTab();
            await tab.InitAsync();
            await tab.Ready;
            var core = tab.Core ?? throw new ReportException("1C oynasi ochilmadi.");
            await CdpInput.PrepareAsync(core);
            await WaitLoggedInAsync(tab, core, ct);

            // 1. Отчеты → Оборотно-сальдовая ведомость
            // 1C endigina yuklangan bo'lsa birinchi bosish bo'limni ochmasligi mumkin — 5 martagacha qayta bosiladi
            for (var attempt = 1; ; attempt++)
            {
                await ClickAsync(core, await WaitPointAsync(core, "W.text('.themeBoxName', 'Отчеты')", StepWait, "«Отчеты» bo'limi topilmadi", ct));
                try
                {
                    await ClickAsync(core, await WaitPointAsync(core, "W.text('.functionItemBox', 'Оборотно-сальдовая ведомость')",
                        TimeSpan.FromSeconds(10), "«Оборотно-сальдовая ведомость» havolasi topilmadi", ct));
                    break;
                }
                catch (ReportException) when (attempt < 5) { await Task.Delay(2000, ct); }
            }
            var form = await WaitStringAsync(core, "W.formOf('_НачалоПериода_i0')", StepWait, "ОСВ oynasi ochilmadi", ct);

            // 2. Davr
            await SetDateAsync(core, form + "_НачалоПериода_i0", period.From, ct);
            await SetDateAsync(core, form + "_КонецПериода_i0", period.To, ct);

            // 3. Сформировать
            var before = await EvalAsync<string>(core, "W.reportTitle()", ct) ?? "";
            await ClickAsync(core, await WaitPointAsync(core, $"W.byId({Js(form + "_Сформировать")})", StepWait, "«Сформировать» tugmasi topilmadi", ct));
            var clicked = DateTime.UtcNow;
            await WaitStringAsync(core, () => $"W.reportReady({Js(before)}, {(int)(DateTime.UtcNow - clicked).TotalMilliseconds})", BuildWait,
                "ОСВ shakllanmadi (vaqt tugadi)", ct);

            // 4. Сохранить → Документ HTML (*.htm) → OK; yuklash manzili ushlanadi
            await EvalAsync<bool>(core, "W.hookDownload()", ct);
            await ClickAsync(core, await WaitPointAsync(core, "W.saveButton()", StepWait, "«Сохранить» tugmasi topilmadi", ct));
            await ClickAsync(core, await WaitPointAsync(core, "W.typeBox()", StepWait, "Saqlash oynasi chiqmadi", ct));
            await ClickAsync(core, await WaitPointAsync(core, "W.text('div, span', 'Документ HTML (*.htm)')", StepWait, "HTML turi topilmadi", ct));
            await Task.Delay(300, ct);
            await ClickAsync(core, await WaitPointAsync(core, "W.okButton()", StepWait, "«OK» tugmasi topilmadi", ct));
            await WaitStringAsync(core, "window.__ishWrUrl || ''", StepWait, "1C fayl manzilini bermadi", ct);

            // 5. Jadvalni o'qish va oynani yopish
            var json = await EvalAsync<string>(core, "W.readTable()", ct) ?? "[]";
            await CdpInput.KeyAsync(core, "Escape");
            var rows = JsonSerializer.Deserialize<List<RowDto>>(json) ?? [];
            Log.Write($"1C oynasi: ОСВ {period.From:dd.MM.yyyy}–{period.To:dd.MM.yyyy}, {rows.Count} qator");
            return rows.Select(r => new WebReportRow(r.i, r.c)).ToList();
        }
        finally { gate.Release(); }
    }

    sealed record RowDto(int i, List<string> c);

    /// <summary>1C asosiy oynasi (bo'limlar paneli) yuklanguncha kutadi; kirish oynasi bo'lsa tab oldinga chiqadi — parolni buxgalter kiritadi.</summary>
    static async Task WaitLoggedInAsync(WebTab tab, CoreWebView2 core, CancellationToken ct)
    {
        var start = DateTime.UtcNow;
        var shown = false;
        while (DateTime.UtcNow - start < LoginWait)
        {
            ct.ThrowIfCancellationRequested();
            if (await EvalAsync<bool>(core, "!!document.querySelector('.themeBoxName')", ct))
            {
                // 1C hozirgina yuklangan bo'lsa — boshlang'ich sahifa vidjetlari tugaguncha bosishlar qabul qilinmaydi
                if (DateTime.UtcNow - start > TimeSpan.FromSeconds(1)) await Task.Delay(TimeSpan.FromSeconds(5), ct);
                return;
            }
            if (!shown && DateTime.UtcNow - start > TimeSpan.FromSeconds(3)) { tab.Activate(); shown = true; }
            await Task.Delay(700, ct);
        }
        throw new ReportException("1C oynasiga kirilmadi — 1C tabida login va parolni kiriting va qayta urinib ko'ring.");
    }

    /// <summary>Sana maydoni: bosiladi, hammasi tanlanadi, raqamlar yoziladi (1C niqobi ajratgichlarni o'zi qo'yadi), so'ng tekshiriladi.</summary>
    static async Task SetDateAsync(CoreWebView2 core, string id, DateOnly date, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var current = await EvalAsync<string>(core, $"(document.getElementById({Js(id)})||{{}}).value || ''", ct) ?? "";
            var slash = current.Contains('/');
            var text = attempt == 0
                ? (slash ? date.ToString("MMddyyyy", CultureInfo.InvariantCulture) : date.ToString("ddMMyyyy", CultureInfo.InvariantCulture))
                : (slash ? date.ToString("M/d/yyyy", CultureInfo.InvariantCulture) : date.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture));
            await ClickAsync(core, await WaitPointAsync(core, $"W.byId({Js(id)})", StepWait, "Sana maydoni topilmadi", ct));
            await CdpInput.KeyAsync(core, "a", 2);
            await CdpInput.TypeAsync(core, text, 20);
            await CdpInput.KeyAsync(core, "Tab");
            await Task.Delay(400, ct);
            var value = await EvalAsync<string>(core, $"(document.getElementById({Js(id)})||{{}}).value || ''", ct) ?? "";
            if (ParseDate(value) == date) return;
        }
        throw new ReportException($"ОСВ davrini kiritib bo'lmadi ({date:dd.MM.yyyy}).");
    }

    /// <summary>1C sana maydoni matni: «10/ 1/2026» (en) yoki «01.10.2026» (ru); bo'shliqlar niqobdan.</summary>
    public static DateOnly? ParseDate(string value)
    {
        var v = value.Replace(" ", "").Trim();
        if (DateOnly.TryParseExact(v, ["M/d/yyyy", "MM/dd/yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var en)) return en;
        if (DateOnly.TryParseExact(v, ["dd.MM.yyyy", "d.M.yyyy"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var ru)) return ru;
        return null;
    }

    static async Task ClickAsync(CoreWebView2 core, (double X, double Y) p)
    {
        await CdpInput.ClickAsync(core, p.X, p.Y);
        await Task.Delay(250);
    }

    static async Task<(double X, double Y)> WaitPointAsync(CoreWebView2 core, string expr, TimeSpan wait, string error, CancellationToken ct)
    {
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until)
        {
            var p = await EvalAsync<double[]>(core, expr, ct);
            if (p is { Length: 2 }) return (p[0], p[1]);
            await Task.Delay(300, ct);
        }
        Log.Write("1C oynasi: " + error);
        throw new ReportException("1C oynasi: " + error + ".");
    }

    static Task<string> WaitStringAsync(CoreWebView2 core, string expr, TimeSpan wait, string error, CancellationToken ct) =>
        WaitStringAsync(core, () => expr, wait, error, ct);

    static async Task<string> WaitStringAsync(CoreWebView2 core, Func<string> expr, TimeSpan wait, string error, CancellationToken ct)
    {
        var until = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < until)
        {
            var s = await EvalAsync<string>(core, expr(), ct);
            if (!string.IsNullOrEmpty(s)) return s;
            await Task.Delay(400, ct);
        }
        Log.Write("1C oynasi: " + error);
        throw new ReportException("1C oynasi: " + error + ".");
    }

    static string Js(string s) => JsonSerializer.Serialize(s);

    /// <summary>Sahifada ifoda (Promise bo'lsa kutiladi); yordamchi <c>W</c> har chaqiruvda mavjudligi tekshiriladi.</summary>
    static async Task<T?> EvalAsync<T>(CoreWebView2 core, string expr, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var full = "(async () => { " + Helpers + " return (" + expr + "); })()";
        var raw = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
            JsonSerializer.Serialize(new { expression = full, awaitPromise = true, returnByValue = true }));
        using var doc = JsonDocument.Parse(raw);
        if (doc.RootElement.TryGetProperty("exceptionDetails", out var ex))
            throw new ReportException("1C oynasi skripti: " + (ex.TryGetProperty("exception", out var e) && e.TryGetProperty("description", out var d) ? d.GetString() : ex.ToString()));
        if (!doc.RootElement.TryGetProperty("result", out var r) || !r.TryGetProperty("value", out var v) || v.ValueKind == JsonValueKind.Null) return default;
        return v.Deserialize<T>();
    }

    /// <summary>
    /// Sahifadagi yordamchilar: ko'rinadigan element markazi (CSS piksel), forma prefiksi, hisobot tayyorligi, «Сохранить» oynasi,
    /// yuklash manzilini ushlash (iframe.src — yuklab olinmaydi) va HTML jadvalni qatorlarga ajratish (birinchi katak chekinishi bilan).
    /// </summary>
    const string Helpers = """
        const W = window.__ishWr || (window.__ishWr = (() => {
          const vis = e => { const r = e.getBoundingClientRect(); return r.width > 0 && r.height > 0; };
          const t = e => (e.textContent || '').replace(/\s+/g, ' ').trim();
          const pt = e => { if (!e) return null; const r = e.getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2]; };
          const all = sel => [...document.querySelectorAll(sel)].filter(vis);
          const frames = () => [...document.querySelectorAll('iframe')].map(f => { try { return f.contentDocument; } catch { return null; } }).filter(Boolean);
          return {
            text: (sel, s) => pt(all(sel).filter(e => t(e) === s).pop()),
            byId: id => { const e = document.getElementById(id); return e && vis(e) ? pt(e) : null; },
            formOf: suffix => { const e = all('input').filter(i => i.id.endsWith(suffix)).pop(); return e ? e.id.slice(0, -suffix.length) : ''; },
            reportTitle: () => { for (const d of frames()) { const m = (d.body?.innerText || '').match(/ведомость за [^\n]+/); if (m) return m[0]; } return ''; },
            // Sarlavha kataklari bir necha qatorga bo'linadi — matn bo'shliqlari birlashtirilib tekshiriladi.
            // Davr oldingisi bilan bir xil bo'lsa (sarlavha o'zgarmaydi) — 8 soniya «формируется» ko'rinmasa tayyor deb olinadi.
            reportReady: (before, elapsedMs) => {
              if (all('div, span').some(e => /Отчет формируется|Формирование отчета/.test(t(e)) && e.childElementCount === 0)) return '';
              for (const d of frames()) {
                const m = (d.body?.innerText || '').match(/ведомость за [^\n]+/);
                const full = (d.body?.textContent || '').replace(/\s+/g, ' ');
                if (m && /Сальдо на начало периода/.test(full) && (m[0] !== before || before === '' || elapsedMs > 8000)) return m[0];
              }
              return '';
            },
            saveButton: () => pt(all('[id$=headerTopLine_cmd_SaveButton]').pop()),
            typeBox: () => pt(all('input').filter(i => /\(\*\.\w+\)/.test(i.value || '')).pop()),
            okButton: () => pt(all('a, button, div, span').filter(e => e.childElementCount === 0 && /^(OK|ОК)$/.test(t(e))).pop()),
            hookDownload: () => {
              window.__ishWrUrl = '';
              const p = HTMLIFrameElement.prototype;
              if (!window.__ishWrSrc) {
                window.__ishWrSrc = Object.getOwnPropertyDescriptor(p, 'src');
                Object.defineProperty(p, 'src', {
                  configurable: true,
                  get() { return window.__ishWrSrc.get.call(this); },
                  set(v) {
                    if (window.__ishWrWant && /e1cib\/files\?/.test(String(v))) { window.__ishWrUrl = String(v); window.__ishWrWant = false; return; }
                    window.__ishWrSrc.set.call(this, v);
                  },
                });
              }
              window.__ishWrWant = true;
              return true;
            },
            readTable: async () => {
              const url = new URL(window.__ishWrUrl, location.href).href;
              window.__ishWrUrl = '';
              const r = await fetch(url, { credentials: 'include' });
              if (!r.ok) throw new Error('fayl olinmadi: ' + r.status);
              const html = new TextDecoder('utf-8').decode(await r.arrayBuffer());
              const doc = new DOMParser().parseFromString(html, 'text/html');
              const pad = {};
              for (const st of doc.querySelectorAll('style'))
                st.textContent.replace(/td\.(R\d+C\d+)\s*\{([^}]*)\}/g, (m, c, b) => { const p = /padding-left:\s*(\d+)px/.exec(b); pad[c] = p ? +p[1] : 0; return m; });
              const rows = [...doc.querySelectorAll('tr')].map(tr => {
                const cells = [...tr.cells];
                return { i: cells.length ? (pad[cells[0].className] || 0) : 0, c: cells.map(td => (td.textContent || '').replace(/\s+/g, ' ').trim()) };
              });
              return JSON.stringify(rows);
            },
          };
        })());
        """;
}
