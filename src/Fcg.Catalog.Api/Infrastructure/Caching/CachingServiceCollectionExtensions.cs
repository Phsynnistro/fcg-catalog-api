using Fcg.Catalog.Api.Application.Abstractions;
using Fcg.Catalog.Api.Application.Common;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using StackExchange.Redis;

namespace Fcg.Catalog.Api.Infrastructure.Caching;

public static class CachingServiceCollectionExtensions
{
    /// <summary>Prefixo de TODAS as chaves deste serviço no Redis: evita colisão se outro serviço usar o mesmo Redis.</summary>
    public const string KeyPrefix = "fcg:catalog:";

    public static IServiceCollection AddDistributedCaching(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<CacheOptions>().Bind(configuration.GetSection(CacheOptions.SectionName));

        var connectionString = configuration.GetConnectionString("Redis")
            ?? throw new InvalidOperationException("ConnectionStrings:Redis não configurada (deve vir de um Secret).");

        var redisOptions = ConfigurationOptions.Parse(connectionString);

        // Três ajustes que fazem diferença num CACHE (dado descartável):
        // 1) AbortOnConnectFail=false → a aplicação SOBE mesmo com o Redis fora e reconecta em segundo plano.
        redisOptions.AbortOnConnectFail = false;
        // 2) FailFast → desconectado, o comando falha NA HORA. O padrão enfileira (backlog) até o timeout,
        //    o que somaria segundos de latência a cada requisição enquanto o Redis estiver fora.
        redisOptions.BacklogPolicy = BacklogPolicy.FailFast;
        // 3) Timeouts curtos: esperar 5 s (padrão) por um cache é pior do que ir direto ao banco.
        redisOptions.ConnectTimeout = 2_000;
        redisOptions.AsyncTimeout = 1_000;
        redisOptions.SyncTimeout = 1_000;

        // UM multiplexer por aplicação (singleton): ele é thread-safe e multiplexa todos os comandos em poucas
        // conexões TCP. Criar um por requisição é o erro clássico que esgota sockets.
        services.AddSingleton<IConnectionMultiplexer>(_ => ConnectionMultiplexer.Connect(redisOptions));

        services.AddStackExchangeRedisCache(options => options.InstanceName = KeyPrefix);
        // O IDistributedCache reaproveita o MESMO multiplexer (em vez de abrir conexões próprias).
        services.AddOptions<RedisCacheOptions>()
            .Configure<IServiceProvider>((options, provider) =>
                options.ConnectionMultiplexerFactory = () => Task.FromResult(provider.GetRequiredService<IConnectionMultiplexer>()));

        services.AddSingleton<ICatalogCache, DistributedCatalogCache>();

        // Fora da readiness de propósito: sem cache o serviço continua correto (só mais lento).
        services.AddHealthChecks().AddCheck<RedisHealthCheck>("redis", tags: ["cache"]);

        return services;
    }
}

/// <summary>PING no Redis. Aparece em /health (diagnóstico), não em /health/ready.</summary>
internal sealed class RedisHealthCheck(IConnectionMultiplexer redis) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var latency = await redis.GetDatabase().PingAsync();
            return HealthCheckResult.Healthy($"PING {latency.TotalMilliseconds:0.0} ms");
        }
        catch (Exception ex)
        {
            // Degraded (e não Unhealthy): o serviço funciona sem cache.
            return HealthCheckResult.Degraded("Redis indisponível: respostas vêm direto do banco.", ex);
        }
    }
}
