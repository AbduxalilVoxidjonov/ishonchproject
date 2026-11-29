namespace IshonchCore.OneC.Com;

/// <summary>Bir 1C platformasi o'rnatmasi: versiya, bin papkadagi comcntr.dll va uning haqiqiy bitligi (PE sarlavhadan).</summary>
public sealed record PlatformInstall(Version Version, string ComDll, bool Is64);

/// <summary>
/// Ulanish uchun bitta urinish: qaysi bitlikdagi worker, ProgID (ro'yxatdan o'tgan) yoki DLL (to'g'ridan-to'g'ri).
/// Nomzodlar tartib bilan sinaladi (<see cref="ComWorkerRunner"/>).
/// </summary>
public sealed record ComCandidate(string Label, bool Is64, string ProgId, string Dll, Version? Version)
{
    public static ComCandidate Registered(string progId, bool is64) => new($"{progId} ({(is64 ? 64 : 32)}-bit)", is64, progId, "", null);
    public static ComCandidate Direct(PlatformInstall i) => new($"1C {i.Version} ({(i.Is64 ? 64 : 32)}-bit, to'g'ridan-to'g'ri)", i.Is64, "", i.ComDll, i.Version);
}

/// <summary>Platformani qidirish va nomzodlar tartibi — Windows ga bog'liq bo'lmagan qism (testlanadi).</summary>
public static class PlatformScan
{
    /// <summary>PE fayl 64-bitmi (IMAGE_FILE_MACHINE_AMD64/ARM64); null — PE emas yoki o'qib bo'lmadi.</summary>
    public static bool? PeIs64(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs);
            if (fs.Length < 0x40 || br.ReadUInt16() != 0x5A4D) return null; // "MZ"
            fs.Position = 0x3C;
            var peOffset = br.ReadInt32();
            if (peOffset <= 0 || peOffset > fs.Length - 6) return null;
            fs.Position = peOffset;
            if (br.ReadUInt32() != 0x00004550) return null; // "PE\0\0"
            var machine = br.ReadUInt16();
            return machine switch { 0x8664 or 0xAA64 => true, 0x014C => false, _ => null };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>1CEStart.cfg dagi «InstalledLocation=…» qatorlari (platformalar o'rnatilgan papkalar).</summary>
    public static IReadOnlyList<string> StartCfgLocations(string cfgText) =>
        cfgText.Split('\n')
            .Select(l => l.Trim().TrimStart('﻿'))
            .Where(l => l.StartsWith("InstalledLocation", StringComparison.OrdinalIgnoreCase) && l.Contains('='))
            .Select(l => l[(l.IndexOf('=') + 1)..].Trim().Trim('"'))
            .Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Papkadan platformalarni topadi: «root\8.3.x.y\bin\comcntr.dll» (root — 1cv8 papkasi) yoki root ning o'zi
    /// «…\8.3.x.y» yoki «…\bin» bo'lsa ham.
    /// </summary>
    public static IEnumerable<PlatformInstall> ScanRoot(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) yield break;
        var candidates = new List<string>();
        var name = Path.GetFileName(root.TrimEnd('\\', '/'));
        if (string.Equals(name, "bin", StringComparison.OrdinalIgnoreCase)) candidates.Add(Path.GetDirectoryName(root.TrimEnd('\\', '/'))!);
        else if (System.Version.TryParse(name, out _)) candidates.Add(root);
        else
        {
            IEnumerable<string> dirs;
            try { dirs = Directory.EnumerateDirectories(root).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { yield break; }
            candidates.AddRange(dirs);
        }
        foreach (var dir in candidates)
        {
            if (!System.Version.TryParse(Path.GetFileName(dir.TrimEnd('\\', '/')), out var ver)) continue;
            var dll = Path.Combine(dir, "bin", "comcntr.dll");
            if (!File.Exists(dll)) continue;
            if (PeIs64(dll) is { } is64) yield return new PlatformInstall(ver, dll, is64);
        }
    }

    /// <summary>Takrorlarsiz (DLL yo'li bo'yicha), eng yangi versiya birinchi, bir versiyada 64-bit birinchi.</summary>
    public static IReadOnlyList<PlatformInstall> Normalize(IEnumerable<PlatformInstall> installs) =>
        installs.GroupBy(i => Path.GetFullPath(i.ComDll), StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(i => i.Version).ThenByDescending(i => i.Is64).ToList();

    /// <summary>
    /// Ulanish nomzodlari tartibi:
    /// 1) server talab qilgan versiya aniq bo'lsa — faqat shu versiyadagi DLL lar;
    /// 2) oldin ishlagan nomzod (baza uchun eslab qolingan);
    /// 3) ro'yxatdan o'tgan ProgID lar (64-bit afzal, yoki tanlangan bitlik);
    /// 4) har bir o'rnatilgan comcntr.dll — to'g'ridan-to'g'ri (ro'yxatdan o'tmasdan). Ko'pi bilan 12 ta.
    /// </summary>
    public static IReadOnlyList<ComCandidate> Candidates(
        IReadOnlyList<PlatformInstall> installs, IReadOnlyList<ComCandidate> registered,
        ComCandidate? remembered = null, Version? required = null, bool? preferred64 = null, bool os64 = true)
    {
        var list = new List<ComCandidate>();
        void Add(ComCandidate c)
        {
            if (!os64 && c.Is64) return;
            if (list.Any(x => x.Is64 == c.Is64 && string.Equals(x.ProgId, c.ProgId, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(x.Dll, c.Dll, StringComparison.OrdinalIgnoreCase))) return;
            list.Add(c);
        }

        if (required is not null)
        {
            foreach (var i in installs.Where(i => SameBuild(i.Version, required)).OrderByDescending(i => i.Is64 == (preferred64 ?? true)))
                Add(ComCandidate.Direct(i));
            return list;
        }

        if (remembered is not null) Add(remembered);
        var pref = preferred64 ?? os64;
        foreach (var r in registered.OrderByDescending(r => r.Is64 == pref)) Add(r);
        foreach (var i in installs.OrderByDescending(i => i.Version).ThenByDescending(i => i.Is64 == pref)) Add(ComCandidate.Direct(i));
        return list.Take(12).ToList();
    }

    static bool SameBuild(Version a, Version b) => a.Major == b.Major && a.Minor == b.Minor && a.Build == b.Build && (b.Revision < 0 || a.Revision == b.Revision);
}
