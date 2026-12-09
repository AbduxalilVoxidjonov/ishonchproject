using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using IshonchDesktop.Cheklar;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Ijara;

/// <summary>
/// «Ijara» bo'limining C# tomoni: ERI kalit bilan kirib (my.soliq.uz sessiyasi ijara.soliq.uz uchun ham shu), ijara shartnomalari
/// ro'yxatini (kiruvchi / chiquvchi, holat bo'yicha) o'qiydi va tanlanganlarning Guvohnomasini (PDF) papkaga yuklaydi.
/// Soliqqa hech narsa yuborilmaydi va o'zgartirilmaydi; token faqat xotirada.
/// </summary>
public sealed class IjaraHost : IDisposable
{
    const string Api = "https://ijara.soliq.uz/api/rent/client/";
    const int PageSize = 100;

    readonly object gate = new();
    List<EImzoCert> keys = [];
    SoliqChecksApi? api;
    CancellationTokenSource? stop;
    string busyKind = "";
    string status = "Tayyor";
    string login = "out"; // out | progress | in
    (string Name, string Tin)? user;
    string? lastError;
    int ver;

    // hisoblagich (info-panel): kiruvchi / chiquvchi → [{state, name, count}]
    List<object> panelIn = [], panelOut = [];
    // ko'rinayotgan ro'yxat
    string dir = "in";
    int stateSel = 20;
    List<Row> rows = [];
    bool listLoaded;
    // yuklash
    string folder = "";
    int dlDone, dlTotal, dlFail;
    string? dlCurrent;
    readonly List<string> dlErrors = [];
    static string lastFolder = "";
    // kesh: har STIR uchun ro'yxatlar (shifrlangan fayl); ko'rinish darhol keshdan chiqadi, so'ng soliqdan o'zgargani tekshiriladi
    KabinetCache? cache;
    int curKey = -1;       // joriy firma (kalit indeksi)
    string at = "";        // ko'rinayotgan ro'yxat qachon olingan
    bool cached;           // ro'yxat keshdan (hali yangilanmagan)
    static string CacheDir => Path.Combine(Paths.AppData, "ijara-kesh");
    static string Stamp(DateTime t) => t.ToString("dd.MM HH:mm", System.Globalization.CultureInfo.InvariantCulture);
    static string ListKey(string d, int st) => $"list:{d}:{st}";
    static string Tin(EImzoCert c) => c.OrgTin.Length > 0 ? c.OrgTin : c.Pinfl;

    sealed record Row(long Id, string Begin, string End, string Tin, string Cadastre, string Address, string State, string Created,
        string Lessor, string Lessee, double Month, double All);

    public async Task<object?> HandleAsync(JsonElement msg)
    {
        try
        {
            switch (S(msg, "type"))
            {
                case "state": return State();
                case "keys": Run("keys", LoadKeysAsync); return Ok();
                case "login": Login(msg.GetProperty("key").GetInt32()); return Ok();
                case "logout": Logout(); return Ok();
                case "open":
                    {
                        var d = S(msg, "dir") == "out" ? "out" : "in";
                        var st = msg.TryGetProperty("state", out var s) && s.TryGetInt32(out var si) ? si : 20;
                        lock (gate) { dir = d; stateSel = st; LoadCachedRows(); ver++; }
                        if (login == "in") Run("list", LoadListAsync); // keshdagi ro'yxat darhol ko'rinadi, o'zgargani fonda tekshiriladi
                        return Ok();
                    }
                case "reload": Run("list", async ct => { await LoadPanelAsync(ct); await LoadListAsync(ct); }); return Ok();
                case "download": return StartDownload(msg);
                case "openFolder":
                    {
                        string f; lock (gate) f = folder;
                        if (f.Length > 0 && Directory.Exists(f)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{f}\"") { UseShellExecute = true });
                        return Ok();
                    }
                case "cancel": stop?.Cancel(); return Ok();
                default: return Fail("Noma'lum so'rov");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or SoliqChecksException or KeyNotFoundException or IOException or HttpRequestException or UnauthorizedAccessException)
        {
            return Fail(e.Message);
        }
    }

    static object Ok() => new { ok = true };
    static object Fail(string error) => new { ok = false, error };
    static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    object State()
    {
        lock (gate)
        {
            var now = DateTime.Now;
            var seen = new Dictionary<string, int>();
            return new
            {
                ok = true,
                keys = keys.Select((k, i) =>
                {
                    var t = KeyTitle(k);
                    seen[t] = seen.GetValueOrDefault(t) + 1;
                    return new { i, title = seen[t] == 1 ? t : $"{t} ({seen[t]})", expired = k.IsExpired(now) };
                }),
                login, user = user is { } u ? new { name = u.Name, tin = u.Tin } : null,
                busy = busyKind.Length > 0, busyKind, status, error = lastError, ver,
                panel = new { @in = panelIn, @out = panelOut },
                dir, state = stateSel, listLoaded, cur = curKey, at, cached,
                preview = login == "progress" && (rows.Count > 0 || panelIn.Count > 0),
                rows = rows.Select(r => new
                {
                    id = r.Id, begin = r.Begin, end = r.End, cadastre = r.Cadastre, address = r.Address, state = r.State, created = r.Created,
                    lessor = r.Lessor, lessee = r.Lessee, month = r.Month, all = r.All,
                }),
                dl = new { done = dlDone, total = dlTotal, fail = dlFail, current = dlCurrent, folder, errors = dlErrors.TakeLast(5) },
            };
        }
    }

    static string KeyTitle(EImzoCert c)
    {
        static string N(string s) => string.Join(' ', s.ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var org = N(c.Org);
        if (c.OrgTin.Length > 0 && org.Length > 0) return $"{c.OrgTin} — {org}";
        var fio = N(c.Person);
        return c.Pinfl.Length > 0 ? $"{c.Pinfl} — {fio}" : fio.Length > 0 ? fio : c.Name;
    }

    // ---- fon ishi ---------------------------------------------------------------------------------

    void Run(string kind, Func<CancellationToken, Task> job)
    {
        CancellationTokenSource cts;
        lock (gate)
        {
            if (busyKind.Length > 0) throw new InvalidOperationException("Boshqa jarayon ketmoqda — tugashini kuting");
            busyKind = kind;
            lastError = null;
            stop = cts = new CancellationTokenSource();
            ver++;
        }
        _ = Task.Run(async () =>
        {
            try { await job(cts.Token); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { lastError = "To'xtatildi"; }
            catch (Exception e)
            {
                lastError = e is EImzoException or SoliqChecksException or HttpRequestException ? e.Message : e.GetType().Name + ": " + e.Message;
                if (e is not (EImzoException or SoliqChecksException)) Log.Error("ijara." + kind, e);
            }
            finally { lock (gate) { busyKind = ""; status = "Tayyor"; ver++; } }
        });
    }

    async Task LoadKeysAsync(CancellationToken ct)
    {
        status = "E-IMZO dan kalitlar olinmoqda...";
        var list = await EImzoClient.ListAsync();
        var now = DateTime.Now;
        lock (gate) keys = list.OrderBy(k => k.IsExpired(now)).ToList();
    }

    void Login(int index)
    {
        EImzoCert cert;
        lock (gate)
        {
            if (index < 0 || index >= keys.Count) throw new InvalidOperationException("Avval kalitni tanlang");
            cert = keys[index];
        }
        Run("login", async ct =>
        {
            lock (gate) { login = "progress"; user = null; curKey = index; }
            UseCache(Tin(cert)); // kirish ketayotganda shu firmaning keshdagi ro'yxati ko'rinadi
            status = "E-IMZO oynasida kalit parolini kiriting...";
            api?.Dispose();
            api = new SoliqChecksApi(m => status = m);
            JsonObject acc;
            try { acc = await api.LoginAsync(cert, ct); }
            catch { lock (gate) login = "out"; throw; }
            var name = (acc["companyName"] ?? acc["name"] ?? acc["fullName"])?.ToString() is { Length: > 0 } nm ? nm : cert.Org;
            var tin = acc["tin"]?.ToString() is { Length: > 0 } tn ? tn : cert.OrgTin.Length > 0 ? cert.OrgTin : cert.Pinfl;
            lock (gate) { user = (name, tin); login = "in"; }
            if (cache?.Tin != tin) UseCache(tin);
            Log.Write($"ijara: kirildi {tin}");
            await LoadPanelAsync(ct);
            await LoadListAsync(ct);
        });
    }

    void Logout()
    {
        stop?.Cancel();
        lock (gate)
        {
            api?.Dispose(); api = null;
            login = "out"; user = null; rows = []; listLoaded = false; panelIn = []; panelOut = []; cache = null; curKey = -1; at = ""; cached = false;
            dlDone = dlTotal = dlFail = 0; dlCurrent = null; dlErrors.Clear(); ver++;
        }
    }

    // ---- ma'lumot ---------------------------------------------------------------------------------

    SoliqChecksApi Need() => api is { LoggedIn: true } a ? a : throw new InvalidOperationException("Avval ERI kalit bilan kiring");

    static string Str(JsonNode? n) => n?.ToString().Trim() ?? "";

    async Task LoadPanelAsync(CancellationToken ct)
    {
        status = "Hisoblagich olinmoqda...";
        var j = await Need().JsonAsync(Api + "contract/info-panel", ct);
        var sig = KabinetCache.Hash(j);
        lock (gate)
        {
            if (cache?.Get("panel")?.Sig == sig) cache.Touch("panel"); else cache?.Set("panel", j, sig);
            panelIn = MapPanel(j?["inComing"]); panelOut = MapPanel(j?["outComing"]); ver++;
        }
    }

    static List<object> MapPanel(JsonNode? a) => (a as JsonArray ?? []).Select(x => (object)new
    {
        state = int.TryParse(Str(x?["state"]), out var s) ? s : 0,
        name = Str(x?["nameUzCyrl"]),   // sayt «UzCyrl» maydonida lotin matnini beradi
        count = int.TryParse(Str(x?["rentCount"]), out var c) ? c : 0,
    }).ToList();

    /// <summary>Joriy firma keshini ochib, hisoblagich va ko'rinayotgan ro'yxatni undan to'ldiradi (kesh bo'lmasa bo'sh).</summary>
    void UseCache(string tin)
    {
        lock (gate)
        {
            cache = tin.Length > 0 ? KabinetCache.Load(tin, CacheDir) : null;
            panelIn = []; panelOut = [];
            if (cache?.Get("panel")?.Data() is { } p) { panelIn = MapPanel(p["inComing"]); panelOut = MapPanel(p["outComing"]); }
            LoadCachedRows();
            ver++;
        }
    }

    /// <summary>gate ichida chaqiriladi.</summary>
    void LoadCachedRows()
    {
        if (cache?.Get(ListKey(dir, stateSel)) is { } e && e.Data() is JsonArray a)
        {
            try { rows = a.Deserialize<List<Row>>() ?? []; listLoaded = true; cached = true; at = Stamp(e.At); return; }
            catch (JsonException) { }
        }
        rows = []; listLoaded = false; cached = false; at = "";
    }

    async Task LoadListAsync(CancellationToken ct)
    {
        string d; int st;
        lock (gate) { d = dir; st = stateSel; }
        var type = d == "in" ? 2 : 1; // myRentType: 2 — kiruvchi, 1 — chiquvchi
        var all = new List<Row>();
        for (var page = 0; page < 200; page++)
        {
            status = $"Shartnomalar olinmoqda... ({all.Count})";
            var j = await Need().JsonAsync($"{Api}contract/get-list/by-params?myRentType={type}&state={st}&page={page}&size={PageSize}", ct);
            var arr = j as JsonArray ?? j?["content"] as JsonArray ?? j?["data"] as JsonArray ?? [];
            foreach (var x in arr)
            {
                if (x is null || !long.TryParse(Str(x["id"]), out var id)) continue;
                var pinfl = Str(x["fromPinfl"]);
                string Who(string p) => Str(x[p + "YurName"]).Length > 0 ? Str(x[p + "YurName"]) : Str(x[p + "Fio"]);
                all.Add(new Row(id, Str(x["beginDate"]), Str(x["endDate"]), pinfl.Length > 0 ? pinfl : Str(x["fromTin"]),
                    Str(x["objectCode"]), Str(x["objectAddress"]), Str(x["stateNameUzLatin"]), Str(x["createdAt"]),
                    Who("from"), Who("to"),
                    double.TryParse(Str(x["monthSum"]), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var m) ? m : 0,
                    double.TryParse(Str(x["allSum"]), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a) ? a : 0));
            }
            if (arr.Count < PageSize) break;
        }
        var node = JsonSerializer.SerializeToNode(all);
        var sig = KabinetCache.Hash(node);
        var key = ListKey(d, st);
        lock (gate)
        {
            if (cache is { } c) { if (c.Get(key)?.Sig == sig) c.Touch(key); else c.Set(key, node, sig); }
            if (dir == d && stateSel == st) { rows = all; listLoaded = true; cached = false; at = Stamp(DateTime.Now); ver++; }
        }
    }

    // ---- Guvohnomalarni yuklash --------------------------------------------------------------------

    object StartDownload(JsonElement msg)
    {
        var ids = new HashSet<long>();
        if (msg.TryGetProperty("ids", out var arr) && arr.ValueKind == JsonValueKind.Array)
            foreach (var e in arr.EnumerateArray()) if (e.TryGetInt64(out var id)) ids.Add(id);
        List<Row> pick;
        lock (gate) pick = rows.Where(r => ids.Contains(r.Id)).ToList();
        if (pick.Count == 0) return Fail("Shartnoma tanlanmagan");
        Need();

        using var dlg = new FolderBrowserDialog
        {
            Description = "Guvohnomalar (PDF) saqlanadigan papkani tanlang",
            UseDescriptionForTitle = true,
            SelectedPath = lastFolder.Length > 0 && Directory.Exists(lastFolder) ? lastFolder : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dlg.ShowDialog() != DialogResult.OK) return new { ok = true, cancelled = true };
        var dest = dlg.SelectedPath;
        lastFolder = dest;

        Run("download", async ct =>
        {
            lock (gate) { folder = dest; dlDone = 0; dlFail = 0; dlTotal = pick.Count; dlErrors.Clear(); ver++; }
            var a = Need();
            foreach (var r in pick)
            {
                ct.ThrowIfCancellationRequested();
                lock (gate) { dlCurrent = $"{r.Id} {r.Cadastre}"; status = $"Yuklanmoqda: {dlDone + 1}/{dlTotal}"; ver++; }
                try
                {
                    var url = $"{Api}file/download-file/{r.Id}/{r.Begin}/{r.End}?tin={Uri.EscapeDataString(r.Tin)}";
                    var bytes = await a.BytesAsync(url, ct);
                    if (bytes.Length < 5 || bytes[0] != '%' || bytes[1] != 'P' || bytes[2] != 'D' || bytes[3] != 'F')
                        throw new SoliqChecksException("PDF emas");
                    await File.WriteAllBytesAsync(Path.Combine(dest, FileName(r)), bytes, ct);
                    lock (gate) { dlDone++; ver++; }
                }
                catch (Exception e) when (e is SoliqChecksException or HttpRequestException or IOException or UnauthorizedAccessException)
                {
                    Log.Write($"ijara: {r.Id} yuklanmadi — {e.Message}");
                    lock (gate) { dlFail++; dlErrors.Add($"{r.Id}: {e.Message}"); ver++; }
                }
                await Task.Delay(250, ct);
            }
            Log.Write($"ijara: Guvohnoma yuklandi {dlDone}/{dlTotal}, xato {dlFail} → {dest}");
        });
        return new { ok = true, started = true };
    }

    static string FileName(Row r)
    {
        var cad = new string(r.Cadastre.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).Trim('-');
        return cad.Length > 0 ? $"{r.Id}_{cad}.pdf" : $"{r.Id}.pdf";
    }

    public void Dispose()
    {
        stop?.Cancel();
        api?.Dispose();
    }
}
