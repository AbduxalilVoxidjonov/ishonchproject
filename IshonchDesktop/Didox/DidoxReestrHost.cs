using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using IshonchDesktop.Cheklar;
using IshonchDesktop.Crm;
using IshonchDesktop.Models;

namespace IshonchDesktop.Didox;

/// <summary>«Didoxdan reestrni yuklash» sozlamalari (oxirgi tanlovlar).</summary>
public sealed class DidoxReestrSettings
{
    public string? OutDir { get; set; }
    public List<string> Tins { get; set; } = [];
    public bool Incoming { get; set; } = true;
    public bool Outgoing { get; set; }
    public bool Reestr { get; set; } = true;
    public bool Fakturalar { get; set; }
    public List<string> Statuses { get; set; } = ["signed"];

    static string FilePath => Path.Combine(Paths.AppData, "didox-reestr.json");

    public static DidoxReestrSettings Load()
    {
        try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<DidoxReestrSettings>(File.ReadAllText(FilePath)) ?? new() : new(); }
        catch (Exception e) { Log.Error("didox.settings", e); return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(FilePath, JsonSerializer.Serialize(this)); }
        catch (Exception e) { Log.Error("didox.settings", e); }
    }
}

/// <summary>
/// «Didoxdan reestrni yuklash» bo'limi (Faktura yuklash dasturidan ko'chirilgan): tanlangan firmalar uchun Didox «Кенгайтирилган реестр»ini
/// (kiruvchi / chiquvchi) va fakturalar ro'yxatini tovar qatorlari bilan Excelga yuklaydi. Didox'ga firma ERI kaliti bilan kiriladi.
/// Hech narsa imzolanmaydi, tasdiqlanmaydi yoki rad etilmaydi — faqat o'qiladi.
/// </summary>
public sealed class DidoxReestrHost : IDisposable
{
    readonly Control owner;
    readonly object gate = new();
    readonly DidoxReestrSettings settings = DidoxReestrSettings.Load();
    readonly List<object> logs = [];
    readonly DidoxContracts didox = new();

    sealed record FirmInfo(string Tin, string Name, bool Expired);

    List<FirmInfo> firms = [];
    bool keysLoading;
    string keysError = "";
    CancellationTokenSource? stop;
    bool busy;
    string status = "Tayyor";
    (int Done, int Total) progress;
    int saved, errors;
    string? lastError;
    string outDir;
    readonly List<string> results = [];

    public DidoxReestrHost(Control owner)
    {
        this.owner = owner;
        outDir = settings.OutDir is { Length: > 0 } d ? d : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Didox_reestr");
        DidoxContracts.KeyPicker ??= (f, certs) => EImzoKeyForm.PickAsync(owner.FindForm(), f, certs);
        _ = LoadKeysAsync();
    }

    // ---- sahifa so'rovlari ------------------------------------------------------------------------

    public async Task<object?> HandleAsync(JsonElement msg)
    {
        try
        {
            switch (S(msg, "type"))
            {
                case "state": return State(msg.TryGetProperty("since", out var s) && s.TryGetInt32(out var n) ? n : 0);
                case "keys": _ = LoadKeysAsync(); return Ok();
                case "start": Start(msg); return Ok();
                case "stop": stop?.Cancel(); return Ok();
                case "pickDir": return PickFolder();
                case "setDir":
                    if (S(msg, "dir").Trim() is { Length: > 0 } nd) { outDir = nd; settings.OutDir = nd; settings.Save(); }
                    return Ok();
                case "openDir": return OpenDir(S(msg, "dir"));
                case "openFile": return OpenFile(S(msg, "path"));
                default: return Fail("Noma'lum so'rov");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or KeyNotFoundException or EImzoException)
        {
            return Fail(e.Message);
        }
    }

    static object Ok() => new { ok = true };
    static object Fail(string error) => new { ok = false, error };
    static string S(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static bool B(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static List<string> L(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : [];

    object State(int since)
    {
        lock (gate)
        {
            return new
            {
                version = AppInfo.Text,
                firms = firms.Select(f => new { tin = f.Tin, name = f.Name, expired = f.Expired }),
                keysLoading, keysError,
                busy, status,
                progress = new { done = progress.Done, total = progress.Total },
                stats = new { saved, err = errors },
                logs = logs.Skip(Math.Clamp(since, 0, logs.Count)).ToList(), logCount = logs.Count,
                outDir, error = lastError, results = results.ToList(),
                saved = new { tins = settings.Tins, incoming = settings.Incoming, outgoing = settings.Outgoing, reestr = settings.Reestr, fakturalar = settings.Fakturalar, statuses = settings.Statuses },
                statuses = DidoxInvoices.StatusGroups.Select(g => new { key = g.Key, name = g.Name }),
            };
        }
    }

    void Write(string msg, string cls = "")
    {
        if (cls.Length == 0)
        {
            var m = msg.TrimStart();
            cls = msg.Contains("XATOLIK") || m.StartsWith('!') ? "err" : msg.StartsWith("===") ? "head" : msg.Contains("->") ? "ok" : "";
        }
        var now = DateTime.Now;
        lock (gate) logs.Add(new { t = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture), c = cls, m = msg });
        try
        {
            Directory.CreateDirectory(outDir);
            File.AppendAllText(Path.Combine(outDir, "jurnal.txt"), $"{now:yyyy-MM-dd HH:mm:ss}  {msg}\n");
        }
        catch { /* jurnal fayliga yozilmasa ham ishlaydi */ }
    }

    // ---- firmalar (E-IMZO kalitlaridan) --------------------------------------------------------------

    async Task LoadKeysAsync()
    {
        lock (gate) { if (keysLoading) return; keysLoading = true; keysError = ""; }
        try
        {
            var certs = await EImzoClient.ListAsync();
            var now = DateTime.Now;
            var list = certs.Where(c => c.OrgTin.Length > 0)
                .GroupBy(c => c.OrgTin)
                .Select(g => new FirmInfo(g.Key, string.Join(' ', (g.Select(c => c.Org).FirstOrDefault(o => o.Length > 0) ?? g.Key).ToUpperInvariant()
                        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), g.All(c => c.IsExpired(now))))
                .OrderBy(f => f.Expired).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            lock (gate)
            {
                firms = list;
                if (list.Count == 0) keysError = @"E-IMZO'da firma kaliti topilmadi — kalit (.pfx) C:\DSKEYS papkasida yoki ulangan fleshkada bo'lishi kerak.";
            }
        }
        catch (EImzoException e) { lock (gate) keysError = e.Message; }
        catch (Exception e) { Log.Error("didox.keys", e); lock (gate) keysError = e.Message; }
        finally { lock (gate) keysLoading = false; }
    }

    // ---- yuklash --------------------------------------------------------------------------------------

    void Start(JsonElement msg)
    {
        var tins = L(msg, "tins");
        var incoming = B(msg, "incoming");
        var outgoing = B(msg, "outgoing");
        var reestr = B(msg, "reestr");
        var fakt = B(msg, "fakturalar");
        var groups = L(msg, "statuses");
        if (tins.Count == 0) throw new InvalidOperationException("Kamida bitta firmani belgilang");
        if (!incoming && !outgoing) throw new InvalidOperationException("Kiruvchi yoki chiquvchi — kamida bittasini belgilang");
        if (!reestr && !fakt) throw new InvalidOperationException("Nima yuklashni belgilang: reestr yoki fakturalar");
        if (!DateOnly.TryParseExact(S(msg, "d1"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d1)
            || !DateOnly.TryParseExact(S(msg, "d2"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d2))
            throw new InvalidOperationException("Sanani to'g'ri kiriting");
        if (d1 > d2) throw new InvalidOperationException("Boshlanish sanasi tugash sanasidan katta");
        if (groups.Count == 0) throw new InvalidOperationException("Kamida bitta hujjat holatini belgilang");
        if (S(msg, "out").Trim() is { Length: > 0 } od) outDir = od;
        var chosen = firms.Where(f => tins.Contains(f.Tin)).ToList();
        if (chosen.Count == 0) throw new InvalidOperationException("Tanlangan firmalar ro'yxatda yo'q — kalitlarni qayta o'qing");

        settings.OutDir = outDir; settings.Tins = tins; settings.Incoming = incoming; settings.Outgoing = outgoing;
        settings.Reestr = reestr; settings.Fakturalar = fakt; settings.Statuses = groups;
        settings.Save();

        CancellationTokenSource cts;
        lock (gate)
        {
            if (busy) throw new InvalidOperationException("Boshqa jarayon ketmoqda");
            busy = true; lastError = null; saved = errors = 0; progress = (0, chosen.Count); results.Clear();
            stop = cts = new CancellationTokenSource();
        }
        var groupSet = groups.ToHashSet();
        _ = Task.Run(async () =>
        {
            try { await RunAsync(chosen, d1, d2, incoming, outgoing, reestr, fakt, groupSet, cts.Token); }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { Write("To'xtatildi.", "err"); }
            catch (Exception e)
            {
                Write("XATOLIK: " + e.Message);
                lastError = e.Message;
                Log.Error("didox.reestr", e);
            }
            finally { lock (gate) { busy = false; status = "Tayyor"; } }
        });
    }

    async Task RunAsync(List<FirmInfo> chosen, DateOnly d1, DateOnly d2, bool incoming, bool outgoing, bool reestr, bool fakt, HashSet<string> groups, CancellationToken ct)
    {
        Write($"=== Didox: {chosen.Count} ta firma, {d1:dd.MM.yyyy} — {d2:dd.MM.yyyy}");
        // Kirish (ERI parol oynasi) ketma-ket — DidoxContracts ichida bitta-bitta; yuklashlar parallel (3 firmagacha)
        using var gate3 = new SemaphoreSlim(3);
        await Task.WhenAll(chosen.Select(async f =>
        {
            await gate3.WaitAsync(ct);
            try
            {
                try { await FirmAsync(f, d1, d2, incoming, outgoing, reestr, fakt, groups, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e)
                {
                    Interlocked.Increment(ref errors);
                    Write($"  ! [{f.Name}] {e.Message}", "err");
                    if (e is not (InvalidOperationException or HttpRequestException)) Log.Error("didox.firma", e);
                }
            }
            finally
            {
                lock (gate) progress = (progress.Done + 1, progress.Total);
                gate3.Release();
            }
        }));
        Write(errors > 0 ? $"TUGADI: {saved} ta fayl saqlandi, {errors} ta xatolik." : $"TUGADI: {saved} ta fayl saqlandi.", errors > 0 ? "" : "ok");
    }

    async Task FirmAsync(FirmInfo f, DateOnly d1, DateOnly d2, bool incoming, bool outgoing, bool reestr, bool fakt, HashSet<string> groups, CancellationToken ct)
    {
        var folder = Path.Combine(outDir, $"{SafeName(f.Name)} ({f.Tin})");
        var period = $"{d1:dd.MM.yyyy}-{d2:dd.MM.yyyy}";
        string? token = null;
        void St(string t) { lock (gate) status = $"{f.Name}: {t}"; }
        async Task<string> Login()
        {
            St("Didox'ga kirilmoqda (ERI kalit)...");
            // kirish (kalit tanlash oynasi) — oyna oqimida
            var t = await (Task<string>)owner.Invoke(() => didox.TokenAsync(new DidoxContracts.Firm(f.Tin, f.Name), St));
            Write($"[{f.Name}] Didox'ga kirildi");
            return t;
        }
        async Task<T> With<T>(Func<string, Task<T>> job)
        {
            token ??= await Login();
            try { return await job(token); }
            catch (DidoxSessionExpiredException)
            {
                DidoxContracts.Drop(token);
                token = await Login();
                return await job(token);
            }
        }

        var statusCodes = string.Join(',', DidoxInvoices.StatusGroups.Where(g => groups.Contains(g.Key)).SelectMany(g => g.Codes).Distinct());
        var opt = new DidoxRegistry.Options(statusCodes, ReuseReady: false);
        foreach (var isOut in new[] { false, true })
        {
            if (isOut ? !outgoing : !incoming) continue;
            var kind = isOut ? "chiquvchi" : "kiruvchi";
            var Kind = isOut ? "Chiquvchi" : "Kiruvchi";
            if (reestr)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(folder, $"Didox reestr {kind} {period}.xlsx");
                var p = await With(t => DidoxRegistry.RequestAsync(t, d1, d2, path, x => St($"{Kind} reestr: {x}"), ct, isOut, null, opt));
                if (p is not null)
                    await With(async t => { await DidoxRegistry.WaitAsync(t, p, path, x => St($"{Kind} reestr: {x}"), ct, null); return 0; });
                Done(path, $"[{f.Name}] {Kind} reestr {period} -> {path}");
            }
            if (fakt)
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(folder, $"Didox fakturalar {kind} {period}.xlsx");
                St($"{Kind} fakturalar ro'yxati o'qilmoqda...");
                var items = await With(t => DidoxInvoices.ListAsync(t, d1, d2, isOut, ct));
                items = DidoxInvoices.FilterStatus(items, groups);
                if (items.Count == 0) { Write($"[{f.Name}] {Kind} fakturalar {period}: mos faktura yo'q", "dim"); continue; }
                Write($"[{f.Name}] {Kind}: ro'yxatda {items.Count} ta faktura, ichini o'qiyapman...");
                var invs = await With(t => DidoxInvoices.LoadAsync(t, items, isOut, (a, b) => St($"{Kind} fakturalar o'qilmoqda {a}/{b}"), ct));
                var notFull = invs.Count(v => !v.Full);
                await Task.Run(() => DidoxInvoices.Save(path, invs, isOut), ct);
                Done(path, $"[{f.Name}] {Kind} fakturalar: {invs.Count} ta{(notFull > 0 ? $" ({notFull} tasining ichi o'qilmadi)" : "")} -> {path}");
            }
        }
    }

    void Done(string path, string msg)
    {
        lock (gate) { saved++; results.Add(path); }
        Write(msg, "ok");
    }

    static string SafeName(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var t = new string(s.Select(c => bad.Contains(c) ? ' ' : c).ToArray()).Trim().TrimEnd('.');
        return t.Length > 80 ? t[..80].Trim() : t.Length > 0 ? t : "firma";
    }

    // ---- papka / fayl ---------------------------------------------------------------------------------

    object PickFolder()
    {
        using var dlg = new FolderBrowserDialog { Description = "Papkani tanlang", UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (Directory.Exists(outDir)) dlg.InitialDirectory = outDir;
        if (dlg.ShowDialog(owner) != DialogResult.OK) return new { ok = true, path = "" };
        outDir = dlg.SelectedPath; settings.OutDir = outDir; settings.Save();
        return new { ok = true, path = dlg.SelectedPath };
    }

    object OpenDir(string dir)
    {
        var d = (dir.Length > 0 ? dir : outDir).Trim();
        Directory.CreateDirectory(d);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{d}\"") { UseShellExecute = true })?.Dispose();
        return Ok();
    }

    object OpenFile(string path)
    {
        if (!File.Exists(path)) return Fail("Fayl topilmadi");
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) { Log.Error("didox.open", e); return Fail("Faylni ochib bo'lmadi: " + e.Message); }
        return Ok();
    }

    public void Dispose() => stop?.Cancel();
}
