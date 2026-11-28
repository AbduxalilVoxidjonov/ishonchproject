using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace IshonchCore.Telegram;

public sealed class TelegramException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Telegram Bot API (faqat yuborish): matn va fayl. Token — @BotFather dan; chat — foydalanuvchi, guruh yoki kanal ID si.
/// Token hech qachon jurnalga yoki xato matniga yozilmaydi.
/// </summary>
public sealed class TelegramClient : IDisposable
{
    public const int MaxMessageLength = 4096;
    public const int MaxFileBytes = 45 * 1024 * 1024; // Bot API cheklovi 50 MB

    readonly HttpClient http;
    readonly string token;

    public TelegramClient(string token, HttpMessageHandler? handler = null, string apiBase = "https://api.telegram.org/")
    {
        token = (token ?? "").Trim();
        if (!IsValidToken(token)) throw new TelegramException("Bot tokeni noto'g'ri ko'rinishda (masalan 123456789:AA…).");
        this.token = token;
        http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.BaseAddress = new Uri(apiBase);
        http.Timeout = TimeSpan.FromSeconds(60);
    }

    /// <summary>"123456789:ABC-def_..." — raqam, ikki nuqta, kamida 30 ta harf/raqam/-/_.</summary>
    public static bool IsValidToken(string token)
    {
        var i = token.IndexOf(':');
        return i > 0 && token[..i].All(char.IsAsciiDigit) && token.Length - i - 1 >= 30
            && token[(i + 1)..].All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    }

    /// <summary>Bot nomini qaytaradi (tokenni tekshirish uchun).</summary>
    public async Task<string> GetBotNameAsync(CancellationToken ct = default)
    {
        using var doc = await CallAsync("getMe", new FormUrlEncodedContent([]), ct);
        var r = doc.RootElement.GetProperty("result");
        return r.TryGetProperty("username", out var u) ? "@" + u.GetString() : r.GetProperty("first_name").GetString() ?? "bot";
    }

    /// <summary>Matn yuboradi; 4096 belgidan uzun bo'lsa qatorlar bo'yicha bo'lib yuboradi.</summary>
    public async Task SendTextAsync(string chatId, string text, CancellationToken ct = default)
    {
        foreach (var part in Split(text))
            using (await CallAsync("sendMessage", new FormUrlEncodedContent(
                [new("chat_id", Chat(chatId)), new("text", part), new("disable_web_page_preview", "true")]), ct)) { }
    }

    public async Task SendFileAsync(string chatId, string fileName, byte[] content, string? caption = null, CancellationToken ct = default)
    {
        if (content.Length == 0) throw new TelegramException("Fayl bo'sh.");
        if (content.Length > MaxFileBytes) throw new TelegramException("Fayl juda katta (Telegram cheklovi).");
        using var form = new MultipartFormDataContent
        {
            { new StringContent(Chat(chatId)), "chat_id" },
        };
        if (!string.IsNullOrWhiteSpace(caption)) form.Add(new StringContent(caption.Length > 1000 ? caption[..1000] + "…" : caption), "caption");
        var file = new ByteArrayContent(content);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "document", SafeFileName(fileName));
        using (await CallAsync("sendDocument", form, ct)) { }
    }

    internal static IEnumerable<string> Split(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new TelegramException("Xabar bo'sh.");
        while (text.Length > MaxMessageLength)
        {
            var cut = text.LastIndexOf('\n', MaxMessageLength - 1);
            if (cut < MaxMessageLength / 2) cut = MaxMessageLength;
            yield return text[..cut].TrimEnd();
            text = text[cut..].TrimStart('\n');
        }
        if (text.Length > 0) yield return text;
    }

    static string Chat(string chatId)
    {
        chatId = (chatId ?? "").Trim();
        var ok = chatId.Length is > 0 and <= 64 && (chatId.StartsWith('@') ? chatId.Skip(1).All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
                                                                          : chatId.TrimStart('-').All(char.IsAsciiDigit) && chatId.TrimStart('-').Length > 0);
        return ok ? chatId : throw new TelegramException("Chat ID noto'g'ri: raqam (masalan 123456789 yoki -100…) yoki @kanal_nomi.");
    }

    static string SafeFileName(string name)
    {
        var clean = string.Concat((name ?? "").Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '"' or '\\' or '/' ? '_' : c)).Trim();
        return clean.Length == 0 ? "hisobot.csv" : clean.Length > 120 ? clean[..120] : clean;
    }

    async Task<JsonDocument> CallAsync(string method, HttpContent content, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await http.PostAsync($"bot{token}/{method}", content, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new TelegramException("Telegram javob bermadi (vaqt tugadi).", e);
        }
        catch (HttpRequestException e)
        {
            // Xabarda URL (token bilan) bo'lishi mumkin — chiqarilmaydi
            throw new TelegramException("Telegram serveriga ulanib bo'lmadi. Internetni tekshiring.", e);
        }
        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            JsonDocument doc;
            try { doc = JsonDocument.Parse(body); }
            catch (JsonException) { throw new TelegramException($"Telegram kutilmagan javob qaytardi ({(int)resp.StatusCode})."); }
            if (doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True) return doc;
            var desc = doc.RootElement.TryGetProperty("description", out var d) ? d.GetString() : null;
            doc.Dispose();
            throw new TelegramException(Describe((int)resp.StatusCode, desc));
        }
    }

    static string Describe(int code, string? desc) => code switch
    {
        401 or 404 => "Bot tokeni noto'g'ri yoki bekor qilingan.",
        403 => "Bot bu chatga yoza olmaydi: botga /start yozing yoki uni guruhga qo'shing.",
        400 when desc?.Contains("chat not found", StringComparison.OrdinalIgnoreCase) == true => "Chat topilmadi: chat ID ni tekshiring va botga /start yozing.",
        429 => "Telegram cheklovi: biroz kutib qayta urinib ko'ring.",
        _ => $"Telegram xatosi ({code}): {desc}",
    };

    public void Dispose() => http.Dispose();
}
