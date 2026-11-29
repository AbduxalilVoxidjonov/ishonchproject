using System.Globalization;
using System.Text.RegularExpressions;

namespace IshonchCore.OneC.Com;

/// <summary>1C/COM xatosining turi — foydalanuvchiga nima qilish kerakligini aytish va qayta urinish/boshqa nomzodga o'tishni hal qilish uchun.</summary>
public enum ComErrorKind
{
    Unknown,
    /// <summary>COMConnector bu bitlikda yo'q yoki ro'yxatdan o'tmagan — boshqa nomzodga o'tiladi.</summary>
    NotRegistered,
    /// <summary>DLL boshqa bitlikda (32/64).</summary>
    WrongBitness,
    /// <summary>Server boshqa versiya talab qiladi («используйте версию 8.3.x»).</summary>
    VersionMismatch,
    AuthFailed,
    License,
    BaseLocked,
    BaseNotFound,
    ServerUnreachable,
    AccessDenied,
    ConnectionLost,
    ConfigUpdate,
    QueryError,
}

public sealed record ComError(ComErrorKind Kind, string Message, Version? RequiredVersion)
{
    /// <summary>Bazaning o'ziga tegishli (ulanish) — obyekt/so'rov xatosidan farqli.</summary>
    public bool BaseLevel => Kind is not (ComErrorKind.QueryError or ComErrorKind.Unknown);

    /// <summary>Boshqa platforma/bitlik nomzodini sinash ma'noli.</summary>
    public bool TryNextCandidate => Kind is ComErrorKind.NotRegistered or ComErrorKind.WrongBitness or ComErrorKind.VersionMismatch;
}

/// <summary>
/// 1C xabarlarini (ruscha/inglizcha matn + HRESULT) turlarga ajratadi va o'zbekcha tushuntiradi.
/// Worker xabar oxiriga «[hr=0x…]» qo'shadi (IshonchComWorker/WorkerProtocol.cs → Describe).
/// </summary>
public static class ComErrors
{
    static readonly Regex Hr = new(@"\[hr=0x(?<hr>[0-9A-Fa-f]{8})\]", RegexOptions.Compiled);
    static readonly Regex Version = new(@"(?:используйте|использовать|use)\s+(?:верси[юяи]\s+)?(?:version\s+)?(?<v>8\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ServerVersion = new(@"верси[июя]\s+сервера\s*\(?(?<v>8\.\d+\.\d+\.\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    static readonly (ComErrorKind Kind, Regex Pattern)[] Rules =
    [
        (ComErrorKind.NotRegistered, R(@"^CLASS_NOT_REGISTERED|Класс не зарегистрирован|Class not registered|Недопустимая строка с указанием класса|Invalid class string")),
        (ComErrorKind.WrongBitness, R(@"^WRONG_BITNESS")),
        (ComErrorKind.VersionMismatch, R(@"не соответствует верси|Версия клиента|version of the client|версия компоненты|different version")),
        (ComErrorKind.AuthFailed, R(@"Идентификация пользователя не выполнена|неверн\w*\s+(?:им[яи]|парол)|пароль\s+не\s+верен|пользователь\s+не\s+идентифицирован|не задан пользователь|authentication failed|invalid (?:user|password)|user is not identified")),
        (ComErrorKind.License, R(@"лицензи|license")),
        (ComErrorKind.BaseLocked, R(@"монопольн|установлена блокировка|блокировка начала сеансов|exclusive mode|session start is locked")),
        (ComErrorKind.BaseNotFound, R(@"Информационная база не обнаружена|не найдена информационная база|база\s+.*\s+не\s+(?:найдена|обнаружена)|infobase not found|infobase .* not found")),
        (ComErrorKind.ServerUnreachable, R(@"Сервер 1С:Предприятия не обнаружен|не удалось подключиться к серверу|Не удается установить соединение|server not found|connection refused|Удаленный хост принудительно|сетевая ошибка|Network error")),
        (ComErrorKind.AccessDenied, R(@"Нарушение прав доступа|Недостаточно прав|access (?:is )?denied|Access violation")),
        (ComErrorKind.ConfigUpdate, R(@"требуется обновление|конфигурация базы данных не соответствует|необходимо выполнить обновление|update the infobase")),
        (ComErrorKind.QueryError, R(@"Ошибка (?:при )?(?:вызова|выполнения) (?:метода|запроса)|Поле не найдено|Синтаксическая ошибка|Ошибка в запросе|Query error")),
    ];

    static Regex R(string p) => new(p, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static ComError Classify(string raw)
    {
        raw ??= "";
        var hr = Hr.Match(raw) is { Success: true } m ? uint.Parse(m.Groups["hr"].Value, NumberStyles.HexNumber) : 0u;
        var text = Hr.Replace(raw, "").Trim();
        var kind = ComErrorKind.Unknown;

        if (hr is 0x80040154 or 0x800401F3 or 0x8002801D) kind = ComErrorKind.NotRegistered;
        else if (hr is 0x80010108 or 0x800706BA or 0x800706BE) kind = ComErrorKind.ConnectionLost;
        if (kind == ComErrorKind.Unknown || kind == ComErrorKind.NotRegistered)
            foreach (var (k, p) in Rules)
                if (p.IsMatch(text)) { kind = k; break; }

        Version? required = null;
        var vm = Version.Match(text);
        if (!vm.Success) vm = ServerVersion.Match(text);
        if (vm.Success && System.Version.TryParse(vm.Groups["v"].Value, out var v)) { required = v; kind = ComErrorKind.VersionMismatch; }

        return new ComError(kind, text, required);
    }

    /// <summary>Foydalanuvchiga: nima bo'ldi va nima qilish kerak (o'zbekcha) + 1C ning asl matni.</summary>
    public static string Explain(ComError e)
    {
        var hint = e.Kind switch
        {
            ComErrorKind.NotRegistered => "1C COM komponenti (comcntr.dll) topilmadi yoki ishlamadi. 1C platformasi o'rnatilganini tekshiring yoki OData rejimini tanlang.",
            ComErrorKind.WrongBitness => "comcntr.dll bitligi (32/64) mos emas — boshqa platforma sinab ko'rildi.",
            ComErrorKind.VersionMismatch => e.RequiredVersion is { } v
                ? $"1C server {v} versiyasini talab qiladi, bu kompyuterda u o'rnatilmagan. 1C {v} platformasini o'rnating."
                : "1C platformasi versiyasi server versiyasiga mos emas. Server bilan bir xil versiyani o'rnating.",
            ComErrorKind.AuthFailed => "1C foydalanuvchi nomi yoki paroli noto'g'ri. Ulanish sozlamalarida tekshiring.",
            ComErrorKind.License => "1C litsenziyasi yetmadi (barcha litsenziyalar band). Keraksiz 1C seanslarini yoping yoki keyinroq urinib ko'ring.",
            ComErrorKind.BaseLocked => "Baza bloklangan (monopol rejim yoki seanslar taqiqlangan — masalan yangilanish ketmoqda). Keyinroq urinib ko'ring.",
            ComErrorKind.BaseNotFound => "Serverda bunday nomli baza topilmadi. Server va baza nomini tekshiring.",
            ComErrorKind.ServerUnreachable => "1C serveriga ulanib bo'lmadi (tarmoq, server nomi yoki 1541 port). Server ishlayotganini tekshiring.",
            ComErrorKind.AccessDenied => "1C foydalanuvchisida bu amal uchun huquq yetarli emas.",
            ComErrorKind.ConnectionLost => "1C bilan aloqa uzildi. Qayta urinib ko'ring.",
            ComErrorKind.ConfigUpdate => "Bazada konfiguratsiyani yangilash kutilmoqda — 1C ni Konfigurator orqali yangilang.",
            ComErrorKind.QueryError => "1C so'rovni bajarmadi (bu konfiguratsiyada maydon/registr boshqacha bo'lishi mumkin).",
            _ => "1C xatosi.",
        };
        var raw = e.Message.Length > 600 ? e.Message[..600] + "…" : e.Message;
        return raw.Length == 0 ? hint : $"{hint}\n1C: {raw}";
    }
}
