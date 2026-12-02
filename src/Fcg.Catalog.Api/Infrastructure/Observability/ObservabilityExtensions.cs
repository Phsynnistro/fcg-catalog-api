using MongoDB.Driver;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace Fcg.Catalog.Api.Infrastructure.Observability;

/// <summary>
/// Observabilidade com OpenTelemetry: TRACES (Fase 2) e MÉTRICAS (Fase 3, Opção A do Tech Challenge).
///
/// Traces: um único trace atravessa HTTP → PostgreSQL/MongoDB → RabbitMQ → outro microsserviço. O MassTransit
/// grava o contexto W3C (traceparent) nos headers da mensagem e o consumidor continua o MESMO trace.
/// A exportação (OTLP → Jaeger) só é ligada quando OTEL_EXPORTER_OTLP_ENDPOINT existe.
///
/// Métricas: o ASP.NET Core (.NET 8+) já mede cada requisição no instrumento "http.server.request.duration"
/// (histograma, em segundos, com método, rota, status code). Nós só LIGAMOS esse medidor no SDK do OpenTelemetry
/// e o expomos em /metrics no formato texto do Prometheus (modelo PULL: o Prometheus vem buscar).
/// Por que reaproveitar o OpenTelemetry em vez de usar a biblioteca prometheus-net?
///   - uma única API de instrumentação para traces E métricas (o código não fica preso ao fornecedor);
///   - trocar Prometheus por OTLP/Datadog/New Relic amanhã é trocar o EXPORTER, não reinstrumentar a aplicação.
/// </summary>
public static class ObservabilityExtensions
{
    public const string ServiceName = "catalog-api";

    /// <summary>Caminho raspado pelo Prometheus (ver anotações prometheus.io/* no Deployment).</summary>
    public const string MetricsPath = "/metrics";

    public static IServiceCollection AddObservability(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddSingleton<CatalogMetrics>();

        // Exporta traces via OTLP (Jaeger) só quando há coletor configurado: sem ele, o serviço segue sem exportar.
        var exportTraces = !string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

        services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(
                serviceName: ServiceName,
                serviceVersion: typeof(ObservabilityExtensions).Assembly.GetName().Version?.ToString()))
            .WithTracing(tracing =>
            {
                tracing
                    .AddAspNetCoreInstrumentation(options =>
                        options.Filter = context => !IsInfrastructureEndpoint(context.Request.Path)) // probes e scrape geram ruído
                    .AddHttpClientInstrumentation()
                    .AddSource("MassTransit")                     // publish/consume, inclusive a entrega do outbox
                    .AddSource("Npgsql")                          // spans de cada comando SQL
                    .AddSource(MongoTelemetry.ActivitySourceName); // spans nativos do driver oficial do MongoDB (3.x)

                if (exportTraces)
                {
                    // Só TRACES vão por OTLP: o Jaeger é um backend de traces. (UseOtlpExporter, usado na Fase 2,
                    // passaria a mandar métricas e logs para o Jaeger também, que não os armazena.)
                    tracing.AddOtlpExporter(); // endpoint e protocolo lidos das variáveis OTEL_* padrão
                }
            })
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()     // http.server.request.duration → latência, contagem e status code
                .AddHttpClientInstrumentation()     // chamadas de saída (ex.: download do JWKS)
                .AddRuntimeInstrumentation()        // GC, heap, thread pool: ajudam a explicar picos de latência
                .AddMeter(CatalogMetrics.MeterName) // métricas nossas (hit/miss do cache)
                .AddPrometheusExporter());          // leitor PULL: o Prometheus busca em /metrics

        return services;
    }

    /// <summary>
    /// Publica GET /metrics. Fica FORA do gateway: o Kong não publica rota para /metrics, então o endpoint é alcançável
    /// apenas de dentro do cluster (pelo Prometheus). Exposição externa de métricas vaza rotas e volumes de tráfego.
    /// </summary>
    public static WebApplication MapMetricsEndpoint(this WebApplication app)
    {
        app.MapPrometheusScrapingEndpoint(MetricsPath).AllowAnonymous();
        return app;
    }

    private static bool IsInfrastructureEndpoint(PathString path) =>
        path.StartsWithSegments("/health") || path.StartsWithSegments(MetricsPath);
}
