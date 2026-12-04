using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using IshonchCore.OneC.Com;
using IshonchDesktop.Models;
using Microsoft.Win32;

namespace IshonchDesktop.Shell;

/// <summary>
/// Kompyuterdagi 1C platformasi va COM komponenti (comcntr.dll): qaysi versiya, qaysi bitlik, ro'yxatdan o'tganmi.
/// Shunga qarab x86 yoki x64 worker tanlanadi (COM jarayon bitligiga mos bo'lishi shart).
/// </summary>
[SupportedOSPlatform("windows")]
public static class ComPlatform
{
    static readonly string[] ProgIds = ["V83.COMConnector", "V85.COMConnector", "V82.COMConnector"];

    /// <summary>
    /// Kompyuterdagi barcha 1C platformalari (comcntr.dll), bitligi PE sarlavhadan: Program Files va (x86) dagi 1cv8/1cv82,
    /// %LOCALAPPDATA%\Programs\1cv8*, 1CEStart.cfg dagi InstalledLocation, «Программы и компоненты» (Uninstall) yozuvlari,
    /// ro'yxatdan o'tgan COM yo'llari, ishlab turgan 1cv8 jarayonlari va har bir diskning ildizidagi 1cv8 papkalari.
    /// </summary>
    public static IReadOnlyList<PlatformInstall> Installs()
    {
        var roots = new List<string>();
        foreach (var pf in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
            if (pf.Length > 0) { roots.Add(Path.Combine(pf, "1cv8")); roots.Add(Path.Combine(pf, "1cv82")); }
        var programs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        if (Directory.Exists(programs))
            try { roots.AddRange(Directory.EnumerateDirectories(programs, "1cv8*")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        foreach (var cfg in new[]
                 {
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "1C", "1CEStart", "1CEStart.cfg"),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "1C", "1CEStart", "1CEStart.cfg"),
                 })
            try { if (File.Exists(cfg)) roots.AddRange(PlatformScan.StartCfgLocations(File.ReadAllText(cfg))); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        roots.AddRange(UninstallLocations());
        roots.AddRange(RegisteredDlls().Select(d => Path.GetDirectoryName(d)!));
        roots.AddRange(RunningLocations());
        foreach (var drive in SafeDrives())
            foreach (var name in new[] { "1cv8", "1cv82", "1C", "Program Files\\1cv8" })
                roots.Add(Path.Combine(drive, name));

        var list = new List<PlatformInstall>();
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { list.AddRange(PlatformScan.ScanRoot(root)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return PlatformScan.Normalize(list);
    }

    static IEnumerable<string> SafeDrives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Uninstall registridagi 1C:Предприятие yozuvlarining InstallLocation papkalari.</summary>
    static IEnumerable<string> UninstallLocations()
    {
        var result = new List<string>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var un = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if (un is null) continue;
                foreach (var name in un.GetSubKeyNames())
                {
                    using var k = un.OpenSubKey(name);
                    var display = k?.GetValue("DisplayName") as string ?? "";
                    if (!display.Contains("1C:Предприятие", StringComparison.OrdinalIgnoreCase) && !display.Contains("1C:Enterprise", StringComparison.OrdinalIgnoreCase)) continue;
                    if (k?.GetValue("InstallLocation") is string loc && loc.Length > 0) result.Add(loc);
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return result;
    }

    /// <summary>Ishlab turgan 1cv8/1cv8c/1cv8s jarayonlarining bin papkalari.</summary>
    static IEnumerable<string> RunningLocations()
    {
        var result = new List<string>();
        foreach (var name in new[] { "1cv8", "1cv8c", "1cv8s" })
        foreach (var p in Process.GetProcessesByName(name))
        {
            try { if (p.MainModule?.FileName is { } f) result.Add(Path.GetDirectoryName(f)!); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { } // boshqa foydalanuvchi / bitlik
            finally { p.Dispose(); }
        }
        return result;
    }

    /// <summary>Ro'yxatdan o'tgan COMConnector lar: ProgID → CLSID → InprocServer32 (64 va 32-bit registr ko'rinishlari).</summary>
    static IEnumerable<(string ProgId, bool Is64, string Dll)> Registrations()
    {
        var result = new List<(string, bool, string)>();
        foreach (var is64 in Environment.Is64BitOperatingSystem ? new[] { true, false } : [false])
        {
            try
            {
                using var hklm = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, is64 ? RegistryView.Registry64 : RegistryView.Registry32);
                foreach (var id in ProgIds)
                {
                    using var clsid = hklm.OpenSubKey(id + @"\CLSID");
                    if (clsid?.GetValue("") is not string guid) continue;
                    using var server = hklm.OpenSubKey($@"CLSID\{guid}\InprocServer32");
                    if (server?.GetValue("") is string path && File.Exists(Environment.ExpandEnvironmentVariables(path)))
                        result.Add((id, is64, Environment.ExpandEnvironmentVariables(path)));
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // registrni o'qib bo'lmadi — ro'yxatdan o'tmagan deb hisoblaymiz
            }
        }
        return result;
    }

    static IEnumerable<string> RegisteredDlls() => Registrations().Select(r => r.Dll);

    public static bool IsRegistered(bool is64) => Registrations().Any(r => r.Is64 == is64);

    /// <summary>Ulanish nomzodlari (baza uchun oldin ishlagan nomzod birinchi).</summary>
    public static IReadOnlyList<ComCandidate> Candidates(ComCandidate? remembered = null) =>
        PlatformScan.Candidates(Installs(), Registrations().Select(r => ComCandidate.Registered(r.ProgId, r.Is64)).ToList(),
            remembered, os64: Environment.Is64BitOperatingSystem);

    /// <summary>Foydalanuvchiga ko'rsatiladigan holat.</summary>
    public static string Status()
    {
        var installs = Installs();
        if (installs.Count == 0)
            return ThinClientOnly() is { } thin
                ? $"Bu kompyuterda faqat 1C yupqa klienti o'rnatilgan ({thin}) — unda COM qismi (comcntr.dll) bo'lmaydi, shuning uchun COM ishlamaydi. " +
                  "Bazalar serverda turgani muammo emas: COM serverdagi bazaga ham ulanadi, faqat shu kompyuterda 1C platformasi to'liq o'rnatilgan bo'lishi kerak " +
                  "(«1С:Предприятие» va «Модули расширения», serverdagi versiya bilan bir xil) — buni administrator o'rnatadi. Hozircha «1C oynasi» usulini tanlang."
                : "1C platformasi topilmadi (comcntr.dll yo'q) — COM ishlamaydi. «1C oynasi» usulini tanlang yoki shu kompyuterga 1C platformasini to'liq o'rnating.";
        var newest = installs[0];
        var regs = Registrations().ToList();
        var registered = regs.Count == 0
            ? "COM ro'yxatdan o'tmagan — muammo emas: comcntr.dll to'g'ridan-to'g'ri yuklanadi (administrator kerak emas)"
            : "COM ro'yxatdan o'tgan (" + string.Join(", ", regs.Select(r => (r.Is64 ? "64" : "32") + "-bit").Distinct()) + ")";
        var others = installs.Count > 1 ? $" Jami {installs.Count} ta platforma topildi." : "";
        return $"1C {newest.Version} ({(newest.Is64 ? "64" : "32")}-bit) o'rnatilgan.{others} {registered}.";
    }

    /// <summary>
    /// comcntr.dll topilmaganda: yupqa klient (bin\1cv8c.exe, comcntr.dll siz) o'rnatilganmi — %LOCALAPPDATA%\Programs\1cv8*,
    /// Program Files\1cv8* va Program Files (x86)\1cv8* da. Shu bo'lsa uning versiyasi (foydalanuvchiga nega COM ishlamasligini aniq
    /// aytish uchun), aks holda null.
    /// </summary>
    static string? ThinClientOnly()
    {
        var roots = new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        };
        foreach (var programs in roots.Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(programs)) continue;
                foreach (var root in Directory.EnumerateDirectories(programs, "1cv8*"))
                foreach (var dir in Directory.EnumerateDirectories(root))
                    if (File.Exists(Path.Combine(dir, "bin", "1cv8c.exe")) && !File.Exists(Path.Combine(dir, "bin", "comcntr.dll")))
                        return Path.GetFileName(dir);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return null;
    }

    static string WorkersRoot => Path.Combine(Path.GetDirectoryName(Paths.Updates)!, "comworker");

    /// <summary>
    /// Bizning papkadan ishga tushgan, lekin egasiz qolgan IshonchComWorker jarayonlarini to'xtatadi (faqat shu foydalanuvchiniki,
    /// shu Ishonch ishga tushishidan oldin boshlangan — ya'ni oldingi sessiyadan qolgan) va eski versiyalar papkalarini o'chiradi.
    /// </summary>
    public static void CleanupWorkers()
    {
        var root = Path.GetFullPath(WorkersRoot);
        var current = Path.Combine(root, AppInfo.Text);
        DateTime ourStart;
        using (var me = Process.GetCurrentProcess()) ourStart = me.StartTime;
        foreach (var p in Process.GetProcessesByName("IshonchComWorker"))
        {
            try
            {
                var file = p.MainModule?.FileName;
                if (file is null || !Path.GetFullPath(file).StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                // Bu Ishonch ishga tushgandan keyin boshlangan worker — bizniki
                if (p.StartTime >= ourStart) continue;
                p.Kill(entireProcessTree: true);
                Log.Write("Eski COM worker to'xtatildi: " + file);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
            finally { p.Dispose(); }
        }
        if (!Directory.Exists(root)) return;
        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            if (string.Equals(Path.GetFullPath(dir), current, StringComparison.OrdinalIgnoreCase)) continue;
            try { Directory.Delete(dir, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* band — keyingi safar */ }
        }
    }

    /// <summary>Exe ichidagi workerni %LOCALAPPDATA%\Ishonch\comworker\&lt;versiya&gt;\ ga chiqaradi (bor bo'lsa — o'zi).</summary>
    public static string WorkerPath(bool is64)
    {
        var arch = is64 ? "x64" : "x86";
        var dir = Path.Combine(Path.GetDirectoryName(Paths.Updates)!, "comworker", AppInfo.Text, arch);
        var exe = Path.Combine(dir, "IshonchComWorker.exe");
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream($"comworker/{arch}/IshonchComWorker.exe")
            ?? throw new ShellException("COM yordamchisi dasturga joylanmagan (yig'ishda xato).");
        if (File.Exists(exe) && new FileInfo(exe).Length == res.Length) return exe;
        Directory.CreateDirectory(dir);
        var tmp = exe + ".tmp";
        using (var fs = File.Create(tmp)) res.CopyTo(fs);
        File.Move(tmp, exe, overwrite: true);
        return exe;
    }

    static string KeepRoot => Path.Combine(Path.GetDirectoryName(Paths.Updates)!, "comkeep");

    /// <summary>
    /// Saqlanadigan (Ishonch yopilganda ham 1C ga ulangan qoladigan) worker: papka nomi — worker faylining xeshi, shuning uchun
    /// worker o'zgarmagan pub'lar bitta ishlab turgan workerni ishlatadi; o'zgargani yonida yangi papkada. <see cref="CleanupWorkers"/> bularni o'chirmaydi.
    /// </summary>
    public static string KeepWorkerPath(bool is64)
    {
        var arch = is64 ? "x64" : "x86";
        using var res = Assembly.GetExecutingAssembly().GetManifestResourceStream($"comworker/{arch}/IshonchComWorker.exe")
            ?? throw new ShellException("COM yordamchisi dasturga joylanmagan (yig'ishda xato).");
        var bytes = new byte[res.Length];
        res.ReadExactly(bytes);
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..12];
        var dir = Path.Combine(KeepRoot, hash, arch);
        var exe = Path.Combine(dir, "IshonchComWorker.exe");
        if (File.Exists(exe) && new FileInfo(exe).Length == bytes.Length) return exe;
        Directory.CreateDirectory(dir);
        var tmp = exe + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, exe, overwrite: true);
        // Eski (endi ishlatilmaydigan) papkalar — ishlab turgan worker bo'lsa o'chmaydi, keyingi safar
        foreach (var old in Directory.EnumerateDirectories(KeepRoot))
            if (!string.Equals(Path.GetFileName(old), hash, StringComparison.OrdinalIgnoreCase))
                try { Directory.Delete(old, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return exe;
    }

    /// <summary>
    /// Eng yangi comcntr.dll ni regsvr32 bilan ro'yxatdan o'tkazadi (Windows administrator ruxsatini so'raydi).
    /// 64-bit DLL — System32\regsvr32, 32-bit DLL — SysWOW64\regsvr32.
    /// </summary>
    public static async Task<string> RegisterAsync()
    {
        var install = Installs().FirstOrDefault() ?? throw new ShellException("1C platformasi topilmadi — ro'yxatdan o'tkazish mumkin emas.");
        var windir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var regsvr = Path.Combine(windir, install.Is64 || !Environment.Is64BitOperatingSystem ? "System32" : "SysWOW64", "regsvr32.exe");
        var psi = new ProcessStartInfo(regsvr, $"/s \"{install.ComDll}\"") { UseShellExecute = true, Verb = "runas" };
        Process? p;
        try { p = Process.Start(psi); }
        catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223)
        {
            throw new ShellException("Administrator ruxsati berilmadi — ro'yxatdan o'tkazish bekor qilindi.");
        }
        if (p is null) throw new ShellException("regsvr32 ishga tushmadi.");
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new ShellException($"regsvr32 xato bilan tugadi (kod {p.ExitCode}). Fayl: {install.ComDll}");
        Log.Write($"comcntr.dll ro'yxatdan o'tkazildi: {install.ComDll}");
        return $"Ro'yxatdan o'tdi: 1C {install.Version} ({(install.Is64 ? "64" : "32")}-bit). " + Status();
    }
}
