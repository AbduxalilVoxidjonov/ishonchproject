using IshonchCore.Reports;

namespace IshonchCore.OneC.Com;

/// <summary>
/// «Avtomatik» rejim: avval COM; komponent yo'q yoki ishga tushmasa (<see cref="ComNotAvailableException"/>) — OData,
/// va shu sessiya oxirigacha OData da qoladi. Login yoki so'rov xatosi (COM bor, lekin 1C rad etdi) OData ga o'tkazmaydi.
/// </summary>
public sealed class FallbackAccountingData(IAccountingData com, Func<IAccountingData> odata) : IAccountingData
{
    IAccountingData? fallback;
    string? reason;

    public string Name => fallback is null ? com.Name : $"{fallback.Name} (COM ishlamadi: {reason})";

    /// <summary>COM ishlamay OData ga o'tilgan bo'lsa — sababi.</summary>
    public string? FallbackReason => reason;

    async Task<T> Run<T>(Func<IAccountingData, Task<T>> f)
    {
        if (fallback is not null) return await f(fallback);
        try
        {
            return await f(com);
        }
        catch (ComNotAvailableException e)
        {
            reason = e.Message;
            fallback = odata();
            return await f(fallback);
        }
    }

    public Task<IReadOnlyList<AccountTurnover>> TurnoversAsync(Period period, CancellationToken ct) => Run(d => d.TurnoversAsync(period, ct));

    public Task<(decimal Opening, IReadOnlyList<DayTurnover> Days)> DailyAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        Run(d => d.DailyAsync(period, prefixes, ct));

    public Task<IReadOnlyList<PartyBalance>> PartyBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        Run(d => d.PartyBalancesAsync(date, prefixes, ct));

    public Task<IReadOnlyList<string>> AccountCodesAsync(CancellationToken ct) => Run(d => d.AccountCodesAsync(ct));

    public Task<IReadOnlyList<PartyCard>> PartiesAsync(CancellationToken ct) => Run(d => d.PartiesAsync(ct));

    public Task<IReadOnlyList<OneCDocument>> DocumentsAsync(Period period, string kind, CancellationToken ct) => Run(d => d.DocumentsAsync(period, kind, ct));

    public Task<IReadOnlyList<CorrTurnover>> CorrTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        Run(d => d.CorrTurnoversAsync(period, prefixes, ct));

    public Task<IReadOnlyList<SubcontoBalance>> SubcontoBalancesAsync(DateOnly date, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        Run(d => d.SubcontoBalancesAsync(date, prefixes, ct));

    public Task<IReadOnlyList<PartyTurnover>> PartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, bool daily, CancellationToken ct) =>
        Run(d => d.PartyTurnoversAsync(period, prefixes, daily, ct));

    public Task<PartyStatement> PartyStatementAsync(Period period, IReadOnlyList<string> prefixes, string party, CancellationToken ct) =>
        Run(d => d.PartyStatementAsync(period, prefixes, party, ct));

    public Task<IReadOnlyList<SubcontoTurnover>> SubcontoTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        Run(d => d.SubcontoTurnoversAsync(period, prefixes, ct));

    public Task<IReadOnlyList<MaterialTurnover>> MaterialTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        Run(d => d.MaterialTurnoversAsync(period, prefixes, ct));

    public Task<IReadOnlyList<CounterpartyTurnover>> CounterpartyTurnoversAsync(Period period, IReadOnlyList<string> prefixes, CancellationToken ct) =>
        Run(d => d.CounterpartyTurnoversAsync(period, prefixes, ct));
}

/// <summary>COM bu kompyuterda yo'q (masalan comcntr.dll ro'yxatdan o'tmagan): har so'rovda sababi bilan xato.</summary>
public sealed class ComUnavailableRunner(string reason) : IOneCQueryRunner
{
    public Task<IReadOnlyList<string>> AccountingRegistersAsync(CancellationToken ct) => Task.FromException<IReadOnlyList<string>>(new ComNotAvailableException(reason));
    public Task<QueryTable> QueryAsync(string text, IReadOnlyList<QueryParam> parameters, CancellationToken ct) => Task.FromException<QueryTable>(new ComNotAvailableException(reason));
    public void Dispose() { }
}
