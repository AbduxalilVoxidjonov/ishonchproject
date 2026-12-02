using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace IshonchDesktop.Crm;

/// <summary>OCR qilingan so'z: matni va sahifadagi joyi (sahifa o'lchamiga nisbatan 0..1).</summary>
public sealed record OcrWord(string Text, double X, double Y, double W, double H);
public sealed record OcrLine(string Text, List<OcrWord> Words);
/// <summary>Sahifa: rasm (PNG), piksel o'lchami va qatorlar.</summary>
public sealed record OcrPage(byte[] Png, int Width, int Height, List<OcrLine> Lines);

/// <summary>
/// PDF matnini Windows'ning o'z vositalari bilan o'qiydi: sahifalar rasmga aylantiriladi (Windows.Data.Pdf) va
/// OCR qilinadi (Windows.Media.Ocr). Skanerlangan (rasm) PDF ham, matnli PDF ham bir xil o'qiladi.
/// So'zlarning joyi ham qaytadi — ko'rish oynasida maqsad manbasini sariq bilan belgilash uchun.
/// Tashqi kutubxona va internet kerak emas; PDF fayli o'zgartirilmaydi. Kirill uchun Windows'da rus OCR tili o'rnatilgan bo'lishi kerak.
/// </summary>
public static class PdfOcr
{
    /// <summary>OCR tili: rus (kirill) bo'lsa o'sha, bo'lmasa foydalanuvchi tillaridan biri.</summary>
    static OcrEngine? Engine()
    {
        foreach (var tag in new[] { "ru", "ru-RU", "uz-Cyrl", "uz-Latn" })
        {
            try
            {
                var lang = new Language(tag);
                if (OcrEngine.IsLanguageSupported(lang)) return OcrEngine.TryCreateFromLanguage(lang);
            }
            catch { /* til yo'q */ }
        }
        return OcrEngine.TryCreateFromUserProfileLanguages();
    }

    public static bool HasCyrillic => OcrEngine.AvailableRecognizerLanguages.Any(l => l.LanguageTag.StartsWith("ru") || l.LanguageTag.StartsWith("uz-Cyrl"));

    /// <summary>PDF ning birinchi <paramref name="maxPages"/> sahifasi matni (sahifalar orasida bo'sh qator).</summary>
    public static async Task<string> ReadAsync(byte[] pdf, int maxPages = DefaultPages, CancellationToken ct = default) =>
        TextOf(await ReadLayoutAsync(pdf, maxPages, ct));

    public static string TextOf(IEnumerable<OcrPage> pages)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var p in pages)
        {
            foreach (var line in p.Lines) sb.AppendLine(line.Text);
            sb.AppendLine();
        }
        return sb.ToString();
    }

    /// <summary>
    /// PDF ning o'z matn qatlami (OCR siz): matnli PDF da so'zlar hujjatdagidek aniq, nusxalash uchun yaroqli.
    /// Skanerlangan (rasm) sahifada matn yo'q — u bo'sh qaytadi (o'sha sahifaga OCR kerak, <see cref="HasText"/>). Xato bo'lsa null.
    /// So'z joylari sahifaga nisbatan 0..1.
    /// </summary>
    public static List<OcrPage>? TextLayer(byte[] pdf, int maxPages = DefaultPages)
    {
        var pages = new List<OcrPage>();
        try
        {
            lock (PdfiumGate)
            {
                using var reader = Docnet.Core.DocLib.Instance.GetDocReader(pdf, new Docnet.Core.Models.PageDimensions(2));
                for (var i = 0; i < Math.Min(reader.GetPageCount(), maxPages); i++)
                {
                    using var page = reader.GetPageReader(i);
                    double w = page.GetPageWidth(), h = page.GetPageHeight();
                    if (w <= 0 || h <= 0) { pages.Add(new OcrPage([], 0, 0, [])); continue; }
                    var words = new List<OcrWord>();
                    var sb = new System.Text.StringBuilder();
                    int l = 0, t = 0, r = 0, b = 0;
                    void Flush()
                    {
                        if (sb.Length > 0) words.Add(new OcrWord(sb.ToString(), l / w, t / h, (r - l) / w, (b - t) / h));
                        sb.Clear();
                    }
                    foreach (var c in page.GetCharacters())
                    {
                        var x = c.Box;
                        if (char.IsWhiteSpace(c.Char) || char.IsControl(c.Char) || x.Right <= x.Left) { Flush(); continue; }
                        // Harf o'lchami (em) shrift kattaligidan: belgining o'z qutisi (masalan nuqta) juda kichik bo'lishi mumkin.
                        // So'zlar asosan PDF dagi bo'sh joy belgisi bilan ajraladi; bo'sh joysiz katta oraliq yoki boshqa qator — yangi so'z
                        var em = Math.Max(4, c.FontSize * 2);
                        if (sb.Length > 0 && (x.Left - r > em || x.Left < l - em || Math.Abs(x.Bottom - b) > em * 0.6 && Math.Abs(x.Top - t) > em * 0.6)) Flush();
                        if (sb.Length == 0) (l, t, r, b) = (x.Left, x.Top, x.Right, x.Bottom);
                        else (r, t, b) = (Math.Max(r, x.Right), Math.Min(t, x.Top), Math.Max(b, x.Bottom));
                        sb.Append(c.Char);
                    }
                    Flush();
                    pages.Add(new OcrPage([], (int)w, (int)h, ContractRequisites.Rows(words).Select(row => new OcrLine(string.Join(" ", row.Select(z => z.Text)), row)).ToList()));
                }
            }
        }
        catch (Exception e) { Models.Log.Error("PDF matn qatlami", e); return null; }
        return pages;
    }

    /// <summary>Sahifada haqiqiy matn bormi (skan sahifada matn qatlami bo'sh yoki bir-ikki so'z).</summary>
    public static bool HasText(OcrPage page) => page.Lines.Sum(l => l.Words.Sum(w => w.Text.Length)) >= 100;

    /// <summary>Nechta sahifa o'qiladi: skanerlangan shartnomada rekvizitlar (hisob raqam, MFO) odatda oxirgi sahifada bo'ladi.</summary>
    public const int DefaultPages = 15;

    /// <summary>Sahifa rasmining uzun tomoni (piksel) shundan oshmaydi: skaner noto'g'ri o'lcham bilan saqlangan juda katta sahifalar uchun.</summary>
    const double MaxSide = 3600;

    /// <summary>
    /// Sahifada shartnomalarga xos so'zlardan shunchasi ham topilmasa — yonboshlab (90°/270°) yoki teskari (180°) skanerlangan
    /// deb, burib qayta o'qiladi. (Teskari sahifadan ham ko'p «so'z» chiqadi, lekin ular bema'ni — tanish so'z bo'lmaydi.)
    /// </summary>
    const int KnownEnough = 3;

    static readonly Regex Token = new(@"(?<![\p{L}\d])(?:\p{L}{3,}|\d{2,})(?![\p{L}\d])", RegexOptions.Compiled);
    static readonly Regex Known = new(
        @"договор|шартнома|shartnoma|покупател|поставщик|продав|сотувчи|харидор|sotuvchi|xaridor|банк|bank|мфо|mfo|инн|стир|stir|товар|" +
        @"маҳсулот|махсулот|mahsulot|директор|direktor|раҳбар|рахбар|rahbar|оплат|тўлов|тулов|сумма|summa|года|йил|yil|сторон|тараф|taraf|настоящ|ушбу|ushbu|" +
        @"contract|agreement|buyer|seller|supplier|payment",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// O'qilgan matn sifati: «so'z»lar soni (3+ harf yoki 2+ raqam) va shartnomalarda uchraydigan so'zlar (har biri 20 ball).
    /// Teskari turgan sahifadan ham bema'ni «so'z»lar chiqadi — tanish so'zlar to'g'ri yo'nalishni ajratadi.
    /// </summary>
    public static int Quality(string text) => Token.Matches(text).Count + 20 * KnownWords(text);

    /// <summary>Matndagi shartnomalarga xos so'zlar soni (matn to'g'ri yo'nalishda o'qilganining belgisi).</summary>
    public static int KnownWords(string text) => Known.Matches(text).Count;

    /// <summary>
    /// Sahifa noto'g'ri yo'nalishda o'qilgan bo'lishi mumkinmi: tanish so'zlar yo'q yoki «so'z»larga nisbatan juda kam (4% dan oz).
    /// To'g'ri turgan shartnoma sahifasida ular 5–20%; teskari sahifadan ko'p «so'z» chiqadi, lekin tanishlari deyarli bo'lmaydi.
    /// </summary>
    public static bool Suspicious(int tokens, int known) => known < KnownEnough || known * 25 < tokens;

    static string TextOf(OcrResult r) => string.Join("\n", r.Lines.Select(l => l.Text));

    /// <summary>
    /// Sahifalar rasmi va OCR qatorlari (so'z joylari bilan). PDF faqat O'QILADI — o'zi o'zgartirilmaydi: sahifalar xotirada
    /// rasmga aylantirilib o'qiladi. Skanerlangan (rasm) PDF ham shunday o'qiladi; yonboshlab yoki teskari skanerlangan
    /// sahifa o'zi burib o'qiladi (ko'rish oynasida ham to'g'ri turadi).
    /// </summary>
    public static async Task<List<OcrPage>> ReadLayoutAsync(byte[] pdf, int maxPages = DefaultPages, CancellationToken ct = default)
    {
        var engine = Engine() ?? throw new InvalidOperationException("Windows OCR tili topilmadi (rus tilini o'rnating).");
        PdfDocument? doc = null;
        try
        {
            using var mem = new InMemoryRandomAccessStream();
            await mem.WriteAsync(pdf.AsBuffer());
            mem.Seek(0);
            doc = await PdfDocument.LoadFromStreamAsync(mem);
        }
        catch (Exception e) { IshonchDesktop.Models.Log.Write("PDF OCR: Windows PDF ni ochmadi (" + e.Message + ") — PDFium bilan o'qiladi"); }
        var total = doc is not null ? (int)doc.PageCount : PdfiumPageCount(pdf);
        var pages = new List<OcrPage>();
        var stats = new List<string>();
        for (var i = 0; i < Math.Min(total, maxPages); i++)
        {
            ct.ThrowIfCancellationRequested();
            Read? best = null;
            if (doc is not null)
            {
                using var page = doc.GetPage((uint)i);
                // ~200 dpi: kichik shrift ham o'qiladi, OCR chegarasidan (MaxImageDimension) oshmaydi
                var limit = Math.Min(MaxSide, OcrEngine.MaxImageDimension - 10);
                var scale = Math.Min(200.0 / 96.0, limit / Math.Max(page.Size.Width, page.Size.Height));
                using var img = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(img, new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)(page.Size.Width * scale), DestinationHeight = (uint)(page.Size.Height * scale), BitmapEncoderId = BitmapEncoder.PngEncoderId,
                });
                best = await ReadImageAsync(engine, img, "", ct);
            }
            // Windows ba'zi skanerlarni (JBIG2 / JPEG 2000 bilan siqilgan — CamScanner va skaner dasturlari) BO'SH oq sahifa qilib
            // chizadi. Sahifadan deyarli hech narsa o'qilmasa — PDFium (Chrome'ning PDF dvigateli) bilan qayta chiziladi
            if (best is null || best.Words < FewWords)
            {
                try
                {
                    using var img = await PdfiumPageAsync(pdf, i);
                    if (img is not null && await ReadImageAsync(engine, img, "PDFium", ct) is { } alt && (best is null || alt.Words > best.Words)) best = alt;
                }
                catch (Exception e) when (e is not OperationCanceledException) { IshonchDesktop.Models.Log.Write($"PDF OCR: PDFium {i + 1}-sahifa: {e.GetType().Name}: {e.Message}"); }
            }
            if (best is null) continue;
            pages.Add(new OcrPage(best.Png, best.W, best.H, best.Lines));
            stats.Add(best.Words + (best.Note.Length > 0 ? $" ({best.Note})" : ""));
        }
        IshonchDesktop.Models.Log.Write($"PDF OCR: {pages.Count}/{total} sahifa, til {engine.RecognizerLanguage.LanguageTag}, so'zlar: {string.Join(", ", stats)}");
        return pages;
    }

    /// <summary>Sahifadan shuncha so'zdan kam o'qilsa, boshqa PDF dvigateli (PDFium) bilan qayta chizib ko'riladi.</summary>
    const int FewWords = 15;

    sealed record Read(byte[] Png, int W, int H, List<OcrLine> Lines, int Words, string Note);

    /// <summary>Sahifa rasmini (PNG oqimi) OCR qiladi; tanish so'z bo'lmasa — burib ham ko'radi. Qaytgan PNG ko'rish oynasi uchun.</summary>
    static async Task<Read> ReadImageAsync(OcrEngine engine, IRandomAccessStream img, string note, CancellationToken ct)
    {
        var png = new byte[img.Size];
        img.Seek(0);
        await img.ReadAsync(png.AsBuffer(), (uint)png.Length, InputStreamOptions.None);
        img.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(img);
        var bmp = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
        try
        {
            var res = await engine.RecognizeAsync(bmp);
            var text = TextOf(res);
            var (quality, known) = (Quality(text), KnownWords(text));
            var turn = "";
            if (Suspicious(Token.Matches(text).Count, known))
            {
                // Tanish so'z yo'q (yoki juda kam): sahifa yonboshlab yoki teskari skanerlangan bo'lishi mumkin — uch tomonga burib ko'riladi
                var (first, firstKnown) = (quality, known);
                foreach (var (rot, name) in new[] { (BitmapRotation.Clockwise90Degrees, "90°"), (BitmapRotation.Clockwise270Degrees, "270°"), (BitmapRotation.Clockwise180Degrees, "180°") })
                {
                    ct.ThrowIfCancellationRequested();
                    var turned = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                        new BitmapTransform { Rotation = rot }, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
                    var alt = await engine.RecognizeAsync(turned);
                    var altText = TextOf(alt);
                    var (q, k) = (Quality(altText), KnownWords(altText));
                    // Aniq yaxshiroq bo'lsagina: tanish so'zlar paydo bo'lsa, yoki (tanish so'zsiz hujjatda) o'qilgani kamida ikki
                    // baravar ko'paysa. Bo'sh sahifa (imzo/muhr) tasodifiy «so'z»lar uchun burilmaydi
                    var better = k >= KnownEnough ? k > Math.Max(known, firstKnown * 2) : known == 0 && q >= Math.Max(15, first * 2);
                    if (better && q > quality)
                    {
                        bmp.Dispose();
                        (bmp, res, quality, known, turn) = (turned, alt, q, k, name);
                    }
                    else turned.Dispose();
                }
                if (turn.Length > 0) png = await PngAsync(bmp);
            }
            double w = bmp.PixelWidth, h = bmp.PixelHeight;
            var lines = res.Lines.Select(l => new OcrLine(l.Text, l.Words.Select(x => new OcrWord(x.Text,
                x.BoundingRect.X / w, x.BoundingRect.Y / h, x.BoundingRect.Width / w, x.BoundingRect.Height / h)).ToList())).ToList();
            var notes = string.Join(", ", new[] { note, turn.Length > 0 ? "burildi " + turn : "" }.Where(x => x.Length > 0));
            return new Read(png, bmp.PixelWidth, bmp.PixelHeight, lines, lines.Sum(l => l.Words.Count), notes);
        }
        finally { bmp.Dispose(); }
    }

    // ---- PDFium (zaxira dvigatel) --------------------------------------------------------------------------

    static readonly object PdfiumGate = new();

    static int PdfiumPageCount(byte[] pdf)
    {
        lock (PdfiumGate)
        {
            using var reader = Docnet.Core.DocLib.Instance.GetDocReader(pdf, new Docnet.Core.Models.PageDimensions(1));
            return reader.GetPageCount();
        }
    }

    /// <summary>Sahifani PDFium bilan ~200 dpi da chizib, PNG oqimi qilib beradi (chizib bo'lmasa null).</summary>
    static async Task<InMemoryRandomAccessStream?> PdfiumPageAsync(byte[] pdf, int index)
    {
        byte[] raw;
        int w, h;
        lock (PdfiumGate)
        {
            using var reader = Docnet.Core.DocLib.Instance.GetDocReader(pdf, new Docnet.Core.Models.PageDimensions(200.0 / 72.0));
            if (index >= reader.GetPageCount()) return null;
            using var page = reader.GetPageReader(index);
            (w, h) = (page.GetPageWidth(), page.GetPageHeight());
            if (w <= 0 || h <= 0 || Math.Max(w, h) > OcrEngine.MaxImageDimension - 10) return null;
            raw = page.GetImage(new Docnet.Core.Converters.NaiveTransparencyRemover(255, 255, 255)); // BGRA, oq fon
        }
        var s = new InMemoryRandomAccessStream();
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, s);
        enc.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)w, (uint)h, 96, 96, raw);
        await enc.FlushAsync();
        s.Seek(0);
        return s;
    }

    static async Task<byte[]> PngAsync(SoftwareBitmap bmp)
    {
        using var s = new InMemoryRandomAccessStream();
        var enc = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, s);
        enc.SetSoftwareBitmap(bmp);
        await enc.FlushAsync();
        var bytes = new byte[s.Size];
        s.Seek(0);
        await s.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return bytes;
    }
}
