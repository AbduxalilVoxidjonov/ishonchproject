using System.Reflection;

namespace IshonchDesktop.Models;

/// <summary>Dastur versiyasi va yangilanish manbasi.</summary>
public static class AppInfo
{
    /// <summary>Yangilanish uchun GitHub repozitoriy (egasi/nomi). Sozlamalarda o'zgartirish mumkin.</summary>
    public const string DefaultRepo = "AbduxalilVoxidjonov/ishonchproject";

    /// <summary>Release dagi fayl nomi: har bir release da aynan shu nomli bitta exe bo'lishi kerak.</summary>
    public const string AssetName = "Ishonch.exe";

    /// <summary>
    /// Ekranda ko'rinadigan nom (oyna sarlavhasi, xabarlar). Ichki nom «Ishonch» (mahsulot nomi, exe, ma'lumotlar papkasi)
    /// o'zgarmaydi — eski versiyalar yangilanishni shu nom bo'yicha tekshiradi.
    /// </summary>
    public const string DisplayName = "Ishonch-Abduxalil";

    /// <summary>
    /// Sinov nusxasi belgisi: dastur «…\IshonchDbg\pubN\» papkasidan ishga tushgan bo'lsa — «pubN», aks holda null
    /// (o'rnatilgan dasturda sarlavhaga hech narsa qo'shilmaydi). Bir nechta sinov nusxasi bilan adashmaslik uchun.
    /// </summary>
    public static string? BuildTag { get; } = DetectBuildTag(AppContext.BaseDirectory);

    public static string? DetectBuildTag(string? baseDir)
    {
        var dir = new DirectoryInfo((baseDir ?? "").TrimEnd('\\', '/'));
        return dir.Parent?.Name.Equals("IshonchDbg", StringComparison.OrdinalIgnoreCase) == true
               && System.Text.RegularExpressions.Regex.IsMatch(dir.Name, @"^pub\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            ? dir.Name : null;
    }

    /// <summary>
    /// To'liq ko'rinish (hisobotlar, hamma firmalar, AI, tarix, kundalik nazorat va to'liq sozlamalar): faqat sinov nusxalarida
    /// (pubN). Relizda — soddalashtirilgan ko'rinish: bazalar (o'ng tomondagi amallar bilan), E-POS cheklari, sotilmaydigan kodlar.
    /// Sinov nusxasini reliz ko'rinishida ko'rish uchun uning papkasiga «lite.flag» fayli qo'yiladi.
    /// </summary>
    public static bool FullUi { get; } = BuildTag is not null && !File.Exists(Path.Combine(AppContext.BaseDirectory, "lite.flag"));

    /// <summary>Oyna sarlavhasi: «Ishonch-Abduxalil», sinov nusxasida — «Ishonch-Abduxalil · pub60».</summary>
    public static string WindowTitle => BuildTag is { } tag ? $"{DisplayName} · {tag}" : DisplayName;

    /// <summary>Yordam uchun aloqa (Yordam menyusida).</summary>
    public const string SupportPhone = "+998 95 313 44 47";
    public const string SupportTelegram = "ishonchabduxalil";

    public static Version Current { get; } = ReadVersion();

    /// <summary>"0.6.0" ko'rinishida (to'rtinchi raqamsiz).</summary>
    public static string Text => Format(Current);

    public static string Format(Version v) => $"{v.Major}.{Math.Max(v.Minor, 0)}.{Math.Max(v.Build, 0)}";

    /// <summary>"v1.2.3", "1.2.3+abc" yoki "1.2.3-beta" dan Version oladi (noto'g'ri bo'lsa null).</summary>
    public static Version? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var t = text.Trim().TrimStart('v', 'V');
        var cut = t.IndexOfAny(new[] { '+', '-', ' ' });
        if (cut >= 0) t = t[..cut];
        if (!Version.TryParse(t, out var v)) return null;
        return new Version(v.Major, Math.Max(v.Minor, 0), Math.Max(v.Build, 0));
    }

    static Version ReadVersion()
    {
        var asm = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return ParseVersion(info) ?? asm.GetName().Version ?? new Version(0, 0, 0);
    }

    /// <summary>Exe ga yig'ishda yozilgan xatolar yig'uvchisi manzili (bo'lmasa null).</summary>
    public static string? BuiltInCollectorUrl { get; } = Metadata("LogCollectorUrl");
    public static string? BuiltInCollectorKey { get; } = Metadata("LogCollectorKey");
    /// <summary>Exe ga yig'ishda yozilgan Gemini API kaliti (bo'lmasa null — maqsad oddiy qoidalar bilan aniqlanadi).</summary>
    public static string? BuiltInGeminiKey { get; } = Metadata("GeminiApiKey");
    /// <summary>Exe ga yig'ishda yozilgan Telegram bot tokeni va chat ID (xatolar shu botga yuboriladi; bo'lmasa null).</summary>
    public static string? BuiltInTelegramToken { get; } = Metadata("TelegramBotToken");
    public static string? BuiltInTelegramChat { get; } = Metadata("TelegramChatId");

    static string? Metadata(string key) =>
        typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == key)?.Value is { Length: > 0 } v ? v.Trim() : null;

    /// <summary>Bitta faylli (single-file) exe sifatida ishlayaptimi; dasturni ishlab chiqish rejimida avto-almashtirish o'chiriladi.</summary>
    public static bool IsSingleFile => string.IsNullOrEmpty((Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly()).Location);
}
