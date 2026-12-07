namespace TraceDesk.Core;

public sealed record ReproductionStep(string Name, DateTimeOffset Start, DateTimeOffset End, string? Host)
{
    public bool Contains(Exchange exchange) => exchange.Started >= Start && exchange.Started < End &&
        (Host == null || string.Equals(Host, exchange.Host, StringComparison.OrdinalIgnoreCase));
}
