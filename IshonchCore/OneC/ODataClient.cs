using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace IshonchCore.OneC;

/// <summary>Bitta 1C yozuvi: maydon nomi → qiymat (JSON ko'rinishida).</summary>
public sealed class ODataRow(IReadOnlyDictionary<string, JsonElement> fields)
{
    public IReadOnlyDictionary<string, JsonElement> Fields { get; } = fields;

    public string Get(string name) =>
        Fields.TryGetValue(name, out var v) ? ODataClient.Format(v) : "";

    /// <summary>Ro'yxatda ko'rsatish uchun qisqa sarlavha.</summary>
    public string Title
    {
        get
        {
            foreach (var key in new[] { "Description", "Number", "Code", "Ref_Key", "Recorder" })
            {
                var v = Get(key);
                if (v.Length > 0)
                {
                    var date = Get("Date");
                    return key == "Number" && date.Length > 0 ? $"№ {v} — {date}" : v;
                }
            }
            return Fields.Count > 0 ? ODataClient.Format(Fields.First().Value) : "(bo'sh)";
        }
    }
}

/// <summary>1C standart OData interfeysi (<c>/odata/standard.odata/</c>) uchun faqat o'qiydigan klient.</summary>
public sealed class ODataClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public OneCConnection Connection { get; }

    public ODataClient(OneCConnection connection, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        Connection = connection;
        _ownsHttp = true;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = connection.ODataRoot;
        _http.Timeout = timeout ?? TimeSpan.FromSeconds(60);
        _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrEmpty(connection.User))
        {
            // 1C foydalanuvchi nomi kirill harflarida bo'lishi mumkin — UTF-8 bilan kodlaymiz.
            var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{connection.User}:{connection.Password}"));
            _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", token);
        }
    }

    /// <summary>Nashr qilingan barcha obyektlar ro'yxati.</summary>
    public async Task<IReadOnlyList<EntitySet>> GetEntitySetsAsync(CancellationToken ct = default)
    {
        using var doc = await GetJsonAsync("?$format=json", ct);
        var list = new List<EntitySet>();
        if (doc.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString()
                         : item.TryGetProperty("url", out var u) ? u.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name))
                    list.Add(new EntitySet(name));
            }
        }
        return list.OrderBy(e => e.Kind).ThenBy(e => e.ShortName, StringComparer.CurrentCulture).ToList();
    }

    /// <summary>Obyekt yozuvlarini o'qish.</summary>
    public async Task<IReadOnlyList<ODataRow>> QueryAsync(
        string entitySet, int top = 50, string? filter = null, string? select = null, string? orderBy = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entitySet))
            throw new ArgumentException("Obyekt nomi bo'sh.", nameof(entitySet));

        var q = new StringBuilder();
        q.Append(Uri.EscapeDataString(entitySet)).Append("?$format=json");
        if (top > 0) q.Append("&$top=").Append(top);
        if (!string.IsNullOrWhiteSpace(filter)) q.Append("&$filter=").Append(Uri.EscapeDataString(filter));
        if (!string.IsNullOrWhiteSpace(select)) q.Append("&$select=").Append(Uri.EscapeDataString(select));
        if (!string.IsNullOrWhiteSpace(orderBy)) q.Append("&$orderby=").Append(Uri.EscapeDataString(orderBy));

        using var doc = await GetJsonAsync(q.ToString(), ct);
        return ParseRows(doc);
    }

    /// <summary>
    /// Virtual jadval yoki boshqa yo'l bo'yicha so'rov, masalan
    /// <c>AccountingRegister_Хозрасчетный/Balance(Period=datetime'2026-10-31T23:59:59')</c>.
    /// Yo'ldagi kirill harflari kodlanadi, qavs va tirnoqlar o'zgarmaydi.
    /// </summary>
    public async Task<IReadOnlyList<ODataRow>> QueryPathAsync(
        string path, IReadOnlyDictionary<string, string>? query = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Yo'l bo'sh.", nameof(path));
        var q = new StringBuilder(EscapePath(path)).Append("?$format=json");
        if (query is not null)
            foreach (var (k, v) in query)
                q.Append('&').Append(k).Append('=').Append(Uri.EscapeDataString(v));
        using var doc = await GetJsonAsync(q.ToString(), ct);
        return ParseRows(doc);
    }

    /// <summary>ASCII bo'lmagan belgilar va bo'shliqni foiz bilan kodlaydi (OData funksiya sintaksisi saqlanadi).</summary>
    internal static string EscapePath(string path)
    {
        var sb = new StringBuilder(path.Length * 2);
        foreach (var c in path)
        {
            if (c < 128 && c != ' ' && c != '#' && c != '?') sb.Append(c);
            else sb.Append(Uri.EscapeDataString(c.ToString()));
        }
        return sb.ToString();
    }

    private static List<ODataRow> ParseRows(JsonDocument doc)
    {
        var rows = new List<ODataRow>();
        if (doc.RootElement.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                foreach (var p in item.EnumerateObject())
                {
                    // Xizmat maydonlari: "odata.metadata", "Parent@navigationLinkUrl" va h.k.
                    if (p.Name.Contains('@') || p.Name.StartsWith("odata.", StringComparison.Ordinal))
                        continue;
                    dict[p.Name] = p.Value.Clone();
                }
                rows.Add(new ODataRow(dict));
            }
        }
        return rows;
    }

    /// <summary>
    /// Yangi obyekt yaratadi (POST). 1C hujjatni O'TKAZMASDAN (qoralama) yozadi. Javob — yaratilgan yozuv.
    /// </summary>
    public async Task<ODataRow> CreateAsync(string entitySet, System.Text.Json.Nodes.JsonObject body, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(entitySet) || entitySet.Contains('/') || entitySet.Contains('('))
            throw new ArgumentException("Obyekt nomi noto'g'ri.", nameof(entitySet));
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        HttpResponseMessage resp;
        try
        {
            resp = await _http.PostAsync(EscapePath(entitySet) + "?$format=json", content, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OneCException("1C serveri javob bermadi (vaqt tugadi).", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new OneCException($"Serverga ulanib bo'lmadi: {ex.Message}", ex);
        }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new OneCException(DescribeError(resp.StatusCode, text)) { StatusCode = (int)resp.StatusCode };
            using var doc = JsonDocument.Parse(text);
            var dict = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            foreach (var p in doc.RootElement.EnumerateObject())
                if (!p.Name.Contains('@') && !p.Name.StartsWith("odata.", StringComparison.Ordinal)) dict[p.Name] = p.Value.Clone();
            return new ODataRow(dict);
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string relative, CancellationToken ct)
    {
        HttpResponseMessage resp;
        try
        {
            resp = await _http.GetAsync(relative, ct);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new OneCException("1C serveri javob bermadi (vaqt tugadi).", ex);
        }
        catch (HttpRequestException ex)
        {
            throw new OneCException($"Serverga ulanib bo'lmadi: {ex.Message}", ex);
        }

        using (resp)
        {
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new OneCException(DescribeError(resp.StatusCode, body)) { StatusCode = (int)resp.StatusCode };
            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException ex)
            {
                throw new OneCException("Server JSON emas javob qaytardi — manzil OData nashriga mos kelmayapti.", ex);
            }
        }
    }

    internal static string DescribeError(HttpStatusCode code, string body)
    {
        var detail = ExtractODataError(body);
        var text = code switch
        {
            HttpStatusCode.Unauthorized => "Login yoki parol noto'g'ri (401).",
            HttpStatusCode.Forbidden => "Bu foydalanuvchiga ruxsat yo'q (403).",
            HttpStatusCode.NotFound => "Topilmadi (404): OData nashr qilinmagan yoki obyekt tarkibga kiritilmagan.",
            HttpStatusCode.InternalServerError => "1C serverida xato (500).",
            _ => $"Server xatosi: {(int)code} {code}.",
        };
        return detail is null ? text : $"{text} {detail}";
    }

    private static string? ExtractODataError(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            foreach (var key in new[] { "odata.error", "error" })
            {
                if (doc.RootElement.TryGetProperty(key, out var err) &&
                    err.TryGetProperty("message", out var msg))
                {
                    return msg.ValueKind == JsonValueKind.Object && msg.TryGetProperty("value", out var v)
                        ? v.GetString()
                        : msg.ValueKind == JsonValueKind.String ? msg.GetString() : null;
                }
            }
        }
        catch (JsonException)
        {
        }
        return null;
    }

    /// <summary>JSON qiymatini o'qiladigan matnga aylantiradi.</summary>
    public static string Format(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => FormatString(v.GetString() ?? ""),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "Ha",
        JsonValueKind.False => "Yo'q",
        JsonValueKind.Null or JsonValueKind.Undefined => "",
        JsonValueKind.Array => $"[{v.GetArrayLength()} qator]",
        _ => v.GetRawText(),
    };

    private const string EmptyRef = "00000000-0000-0000-0000-000000000000";

    private static string FormatString(string s)
    {
        if (s == EmptyRef || s == "0001-01-01T00:00:00") return "";
        if (s.Length == 19 && s[10] == 'T' && DateTime.TryParse(s, out var dt))
            return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("dd.MM.yyyy") : dt.ToString("dd.MM.yyyy HH:mm");
        return s;
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
