namespace IshonchCore.OneC;

public enum EntityKind
{
    Catalog,
    Document,
    DocumentJournal,
    Constant,
    ChartOfAccounts,
    ChartOfCharacteristicTypes,
    ChartOfCalculationTypes,
    InformationRegister,
    AccumulationRegister,
    AccountingRegister,
    CalculationRegister,
    BusinessProcess,
    Task,
    ExchangePlan,
    Other,
}

/// <summary>OData orqali nashr qilingan 1C obyekti, masalan <c>Catalog_Контрагенты</c>.</summary>
public sealed record EntitySet(string Name)
{
    private static readonly (string Prefix, EntityKind Kind, string Title)[] Prefixes =
    [
        ("Catalog_", EntityKind.Catalog, "Ma'lumotnomalar"),
        ("DocumentJournal_", EntityKind.DocumentJournal, "Hujjatlar jurnallari"),
        ("Document_", EntityKind.Document, "Hujjatlar"),
        ("Constant_", EntityKind.Constant, "Konstantalar"),
        ("ChartOfAccounts_", EntityKind.ChartOfAccounts, "Hisoblar rejalari"),
        ("ChartOfCharacteristicTypes_", EntityKind.ChartOfCharacteristicTypes, "Tavsif turlari rejalari"),
        ("ChartOfCalculationTypes_", EntityKind.ChartOfCalculationTypes, "Hisoblash turlari rejalari"),
        ("InformationRegister_", EntityKind.InformationRegister, "Axborot registrlari"),
        ("AccumulationRegister_", EntityKind.AccumulationRegister, "Jamg'arish registrlari"),
        ("AccountingRegister_", EntityKind.AccountingRegister, "Buxgalteriya registrlari"),
        ("CalculationRegister_", EntityKind.CalculationRegister, "Hisoblash registrlari"),
        ("BusinessProcess_", EntityKind.BusinessProcess, "Biznes-jarayonlar"),
        ("Task_", EntityKind.Task, "Vazifalar"),
        ("ExchangePlan_", EntityKind.ExchangePlan, "Almashuv rejalari"),
    ];

    public EntityKind Kind => Match().Kind;

    public string KindTitle => Match().Title;

    /// <summary>Prefikssiz nom: <c>Catalog_Контрагенты</c> → <c>Контрагенты</c>.</summary>
    public string ShortName
    {
        get
        {
            var m = Match();
            return m.Prefix.Length > 0 ? Name[m.Prefix.Length..] : Name;
        }
    }

    /// <summary>Tabular qism yoki yordamchi to'plam (masalan <c>Document_X_Товары</c>, <c>..._RecordType</c>).</summary>
    public bool IsNested => ShortName.Contains('_');

    private (string Prefix, EntityKind Kind, string Title) Match()
    {
        foreach (var p in Prefixes)
            if (Name.StartsWith(p.Prefix, StringComparison.Ordinal))
                return p;
        return ("", EntityKind.Other, "Boshqa");
    }

    public override string ToString() => Name;
}
