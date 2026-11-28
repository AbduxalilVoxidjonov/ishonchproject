using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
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
    public sealed record Install(Version Version, string ComDll, bool Is64);

    static readonly string[] ProgIds = ["V83.COMConnector", "V85.COMConnector", "V82.COMConnector"];

    /// <summary>Program Files va Program Files (x86) dagi 1cv8\&lt;versiya&gt;\bin\comcntr.dll — eng yangisi birinchi.</summary>
    public static IReadOnlyList<Install> Installs()
    {
        var list = new List<Install>();
        void Scan(string root, bool is64)
        {
            var dir = Path.Combine(root, "1cv8");
            if (!Directory.Exists(dir)) return;
            foreach (var v in Directory.EnumerateDirectories(dir))
            {
                var dll = Path.Combine(v, "bin", "comcntr.dll");
                if (File.Exists(dll) && Version.TryParse(Path.GetFileName(v), out var ver)) list.Add(new Install(ver, dll, is64));
            }
        }
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (Environment.Is64BitOperatingSystem && !string.Equals(pf, pf86, StringComparison.OrdinalIgnoreCase)) Scan(pf, is64: true);
        Scan(pf86, is64: !Environment.Is64BitOperatingSystem);
        return list.OrderByDescending(i => i.Version).ThenByDescending(i => i.Is64).ToList();
    }

    /// <summary>Shu bitlikda COMConnector ro'yxatdan o'tganmi (registrning 64/32 ko'rinishi).</summary>
    public static bool IsRegistered(bool is64)
    {
        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, is64 ? RegistryView.Registry64 : RegistryView.Registry32);
            using var classes = hklm.OpenSubKey(@"SOFTWARE\Classes");
            foreach (var id in ProgIds)
            {
                using var clsid = classes?.OpenSubKey(id + @"\CLSID");
                if (clsid?.GetValue("") is not string guid) continue;
                using var server = classes?.OpenSubKey($@"CLSID\{guid}\InprocServer32");
                if (server?.GetValue("") is string path && File.Exists(Environment.ExpandEnvironmentVariables(path))) return true;
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            // registrni o'qib bo'lmadi — ro'yxatdan o'tmagan deb hisoblaymiz
        }
        return false;
    }

    /// <summary>Qaysi bitlikdagi worker ishlatiladi: ro'yxatdan o'tgan COM bo'yicha (64-bit afzal). null — hech biri yo'q.</summary>
    public static bool? Choose64()
    {
        if (Environment.Is64BitOperatingSystem && IsRegistered(is64: true)) return true;
        if (IsRegistered(is64: false)) return false;
        return null;
    }

    /// <summary>Foydalanuvchiga ko'rsatiladigan holat.</summary>
    public static string Status()
    {
        var installs = Installs();
        if (installs.Count == 0) return "1C platformasi topilmadi (Program Files\\1cv8). COM ishlamaydi — OData ishlatiladi.";
        var newest = installs[0];
        var reg64 = Environment.Is64BitOperatingSystem && IsRegistered(true);
        var reg32 = IsRegistered(false);
        var registered = (reg64, reg32) switch
        {
            (true, true) => "COM ro'yxatdan o'tgan (64 va 32-bit)",
            (true, false) => "COM ro'yxatdan o'tgan (64-bit)",
            (false, true) => "COM ro'yxatdan o'tgan (32-bit)",
            _ => "COM ro'yxatdan o'TMAGAN — «COM ni ro'yxatdan o'tkazish» ni bosing",
        };
        return $"1C {newest.Version} ({(newest.Is64 ? "64" : "32")}-bit) o'rnatilgan. {registered}.";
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
