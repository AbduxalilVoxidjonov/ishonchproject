using System.Diagnostics;
using System.Text;
using IshonchDesktop.Models;
using IshonchDesktop.Shell;

namespace IshonchMac;

/// <summary>
/// ShellService ning macOS qismi: hodisalar Photino oynasiga, buyruqlar xizmat oqimida, maxfiy qiymatlar Keychain bilan,
/// fayllar Finder da. Windows ga xos bo'limlar (1C oynasi ichida avtomatika, markirovka panellari) bu yerda yo'q —
/// «1C ni ochish» bazani odatiy brauzerda (1C veb-mijoz) ochadi.
/// </summary>
sealed class MacShell(BaseStore store, Settings settings, ServiceThread thread, Action<string> send) : ShellService(store, settings)
{
    protected override void Post(string name, object? data)
    {
        try { send(ShellProtocol.Event(name, data)); }
        catch (Exception e) { Log.Error("Hodisa " + name, e); }
    }

    void Notice(string text, string tone = "info") => Post("notice", new { text, tone });

    protected override Task<T> OnUi<T>(Func<Task<T>> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        thread.Post(async _ =>
        {
            try { tcs.SetResult(await f()); }
            catch (Exception e) { tcs.SetException(e); }
        }, null);
        return tcs.Task;
    }

    protected override void RunOnUi(Action a)
    {
        if (thread.IsCurrent) a();
        else thread.Post(_ => a(), null);
    }

    static void Open(params string[] args)
    {
        var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process.Start(psi)?.Dispose();
    }

    protected override void Reveal(string path) => Open("-R", path);

    protected override string Protect(string plain, byte[] entropy) => Keychain.Protect(plain, entropy);
    protected override string? Unprotect(string? enc, byte[] entropy) => Keychain.Unprotect(enc, entropy);

    public override void OpenForBase(BaseEntry b, string action)
    {
        selectedId = b.Id;
        if (action == "oneC" && Uri.TryCreate(b.Url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
        {
            Open(u.AbsoluteUri); // 1C veb-mijoz — odatiy brauzerda
            return;
        }
        Notice("Bu bo'lim hozircha faqat Windows versiyasida. Mac da: Bugun, Hisobotlar, Hamma firmalar, AI, Telegram, akt sverka, solishtirish.");
    }

    public override void OpenApp(string target) =>
        Notice("Bu vosita hozircha faqat Windows versiyasida.");

    public override void OpenBasesFile() => Open("-t", Paths.BasesFile);

    public override void CheckUpdates() =>
        Notice("Mac versiyasi hozircha avtomatik yangilanmaydi: yangisini GitHub reliz sahifasidan yuklab oling.");

    public override void InstallUpdate() => Open($"https://github.com/{AppInfo.DefaultRepo}/releases");

    public override void Help(string action)
    {
        switch (action)
        {
            case "copyPhone": Copy(AppInfo.SupportPhone); break;
            case "telegram": Open($"https://t.me/{AppInfo.SupportTelegram}"); break;
            case "problemLog": if (File.Exists(Log.FilePath)) Open("-R", Log.FilePath); else Notice("Jurnal hali bo'sh."); break;
            case "dataFolder": Open(Paths.AppData); break;
            case "about": Notice($"{AppInfo.DisplayName} {AppInfo.Text} (macOS)"); break;
            default: Notice("Bu sozlama Mac versiyasida yo'q."); break;
        }
    }

    public override void Copy(string text)
    {
        var psi = new ProcessStartInfo("/usr/bin/pbcopy") { RedirectStandardInput = true, UseShellExecute = false };
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(text);
        p.StandardInput.Close();
        p.WaitForExit(5000);
    }
}
