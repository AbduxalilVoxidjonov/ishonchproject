namespace IshonchCore.OneC;

/// <summary>1C bazasiga ulanish parametrlari (veb-nashr qilingan baza).</summary>
/// <param name="BaseUrl">Baza manzili, masalan <c>http://server/TestDB11</c>.</param>
public sealed record OneCConnection(string BaseUrl, string User, string Password)
{
    public const string ODataSuffix = "odata/standard.odata/";

    /// <summary>Standart OData interfeysi ildizi (doim "/" bilan tugaydi).</summary>
    public Uri ODataRoot
    {
        get
        {
            var url = (BaseUrl ?? "").Trim();
            if (url.Length == 0)
                throw new OneCException("Baza manzili kiritilmagan.");
            if (!url.Contains("://", StringComparison.Ordinal))
                url = "http://" + url;

            // Foydalanuvchi to'liq OData manzilini kiritgan bo'lsa ham qabul qilamiz.
            var idx = url.IndexOf("/odata/", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
                url = url[..idx];

            // Veb-klient sahifasidan nusxa olingan manzillar: .../TestDB11/en_US/ yoki .../ru_RU/
            url = url.TrimEnd('/');
            var last = url[(url.LastIndexOf('/') + 1)..];
            if (last.Length == 5 && last[2] == '_' && char.IsLetter(last[0]) && char.IsUpper(last[3]))
                url = url[..url.LastIndexOf('/')];

            if (!Uri.TryCreate(url + "/" + ODataSuffix, UriKind.Absolute, out var uri))
                throw new OneCException($"Manzil noto'g'ri: {BaseUrl}");
            return uri;
        }
    }
}

public sealed class OneCException(string message, Exception? inner = null) : Exception(message, inner)
{
    public int? StatusCode { get; init; }
}
