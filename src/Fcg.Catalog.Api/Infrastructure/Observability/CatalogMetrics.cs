using System.Diagnostics.Metrics;

namespace Fcg.Catalog.Api.Infrastructure.Observability;

/// <summary>
/// Métricas próprias do Catalog, criadas com a API nativa do .NET (System.Diagnostics.Metrics).
/// O código NÃO conhece Prometheus: ele só incrementa contadores; o OpenTelemetry coleta o Meter
/// "Fcg.Catalog" e o exporter traduz para o formato do Prometheus:
///   fcg.cache.lookups  →  fcg_cache_lookups_total{cache_area="game", cache_result="hit"}
///
/// IMeterFactory (em vez de "new Meter") integra o medidor ao container de DI e facilita testes.
/// </summary>
public sealed class CatalogMetrics
{
    public const string MeterName = "Fcg.Catalog";

    private readonly Counter<long> _cacheLookups;

    public CatalogMetrics(IMeterFactory meterFactory)
    {
        var meter = meterFactory.Create(MeterName);

        _cacheLookups = meter.CreateCounter<long>(
            name: "fcg.cache.lookups",
            unit: "{lookup}",
            description: "Consultas ao cache distribuído (Redis) por área e resultado: hit, miss ou error.");
    }

    /// <param name="area">Tipo de dado em cache (game, games-list, review-summary). Cardinalidade BAIXA e fixa.</param>
    /// <param name="result">hit | miss | error.</param>
    public void CacheLookup(string area, string result) =>
        _cacheLookups.Add(1,
            new KeyValuePair<string, object?>("cache.area", area),
            new KeyValuePair<string, object?>("cache.result", result));
}
