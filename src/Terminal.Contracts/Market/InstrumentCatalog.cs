namespace Terminal.Contracts.Market;

public static class Markets
{
    public const string Bist = "BIST";
    public const string Us = "US";
}

public sealed record InstrumentRef(Guid Id, string Code, string Symbol, string Market, string Name, string Currency);

public interface IInstrumentCatalog
{
    Task<IReadOnlyList<InstrumentRef>> FindByIdsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);
}
