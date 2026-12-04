using System.Globalization;
using IshonchDesktop.Epos;

namespace IshonchDesktop.Unmarked;

/// <summary>
/// COM orqali yozilgan chekning qatorlari (1C fon vazifasi «LN» xabarlari) → E-POS uchun <see cref="MarkingReceipt"/>.
/// Xabar: LN \t chek№ \t nom \t IKPU \t miqdor \t narx (QQS'siz) \t summa (QQS'siz) \t QQS summasi [\t kod…].
/// </summary>
public static class ComReceipt
{
    /// <summary>Hujjat qatorlarini xabar qilib chiqaradi (1C kodi; <c>Док</c>, <c>НомерЧека</c> va <c>КодыСтрок</c> — Соответствие НомерСтроки → Массив — oldindan bo'lishi kerak).</summary>
    public const string LinesCode = """
        Для Каждого СтрЛН Из Док.Товары Цикл
        	ТекстЛН = "LN" + Символы.Таб + НомерЧека + Символы.Таб + СтрЛН.Номенклатура.Наименование + Символы.Таб + СокрЛП(СтрЛН.Номенклатура.КодИзКлассификатора)
        		+ Символы.Таб + XMLСтрока(СтрЛН.Количество) + Символы.Таб + XMLСтрока(СтрЛН.Цена) + Символы.Таб + XMLСтрока(СтрЛН.Сумма) + Символы.Таб + XMLСтрока(СтрЛН.СуммаНДС);
        	КодыЛН = КодыСтрок.Получить(СтрЛН.НомерСтроки);
        	Если КодыЛН <> Неопределено Тогда Для Каждого КЛН Из КодыЛН Цикл ТекстЛН = ТекстЛН + Символы.Таб + КЛН; КонецЦикла; КонецЕсли;
        	Сообщить(ТекстЛН);
        КонецЦикла;
        """;

    static decimal D(string s) => decimal.Parse(s, NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>Shu chek raqamiga tegishli «LN» xabarlaridan chek; qator bo'lmasa — null.</summary>
    public static MarkingReceipt? Build(string docNumber, string checkNo, IEnumerable<string> messages, decimal vatRate)
    {
        var lines = new List<ReceiptLine>();
        foreach (var m in messages)
        {
            if (!m.StartsWith("LN\t")) continue;
            var a = m.Split('\t');
            if (a.Length < 8 || a[1] != checkNo) continue;
            var qty = D(a[4]);
            if (qty <= 0) continue;
            var net = D(a[6]);
            var vat = D(a[7]);
            var total = net + vat;
            lines.Add(new ReceiptLine(a[2], qty, Math.Round(total / qty, 2), a.Skip(8).Where(c => c.Length > 0).ToList(),
                MarkingReceipt.Digits17(a[3]), null, (int)Math.Round(vatRate), total, D(a[5]), net, vat));
        }
        return lines.Count == 0 ? null : new MarkingReceipt("№ " + docNumber.TrimStart('0', '-'), true, lines);
    }
}
