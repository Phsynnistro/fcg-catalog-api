using System.Text.Json;
using Fcg.Catalog.Api.Application.Abstractions;
using Fcg.Catalog.Api.Infrastructure.Observability;
using Microsoft.Extensions.Caching.Distributed;

namespace Fcg.Catalog.Api.Infrastructure.Caching;

/// <summary>
/// Implementação de <see cref="ICatalogCache"/> sobre <see cref="IDistributedCache"/> (Redis em produção).
///
/// Por que IDistributedCache e não o IDatabase do StackExchange.Redis direto?
///   - É a abstração do ASP.NET Core: a aplicação não depende do Redis; nos testes usamos MemoryDistributedCache.
///   - Get/Set/Remove com TTL cobrem o cache-aside. Quando precisarmos de estruturas do Redis (INCR, sorted sets,
///     pub/sub), aí sim usamos o IConnectionMultiplexer — ele já está registrado (ver CachingServiceCollectionExtensions).
///
/// Tolerância a falhas: TODA exceção do cache vira "miss" + log de aviso + métrica "error". Cache fora do ar
/// deixa a API mais lenta, nunca indisponível.
/// </summary>
public sealed class DistributedCatalogCache(
    IDistributedCache cache,
    CatalogMetrics metrics,
    ILogger<DistributedCatalogCache> logger) : ICatalogCache
{
    // Web defaults = camelCase, igual à API. O JSON fica legível no "redis-cli GET" (útil na demo).
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const string VersionPrefix = "version:";

    public async Task<T?> GetOrCreateAsync<T>(
        string key, Func<CancellationToken, Task<T?>> factory, TimeSpan ttl, CancellationToken cancellationToken)
        where T : class
    {
        var area = AreaOf(key);
        var cached = await TryReadAsync(key, area, cancellationToken);

        if (cached is not null)
        {
            var value = TryDeserialize<T>(cached, key);
            if (value is not null)
            {
                metrics.CacheLookup(area, "hit");
                return value;
            }
        }

        metrics.CacheLookup(area, "miss");

        // Sem proteção contra "cache stampede": N requisições simultâneas em miss vão N vezes ao banco.
        // Aceitável neste volume; a evolução natural é o HybridCache (.NET 9+), que coalesce as chamadas.
        var fresh = await factory(cancellationToken);
        if (fresh is not null)
        {
            await TryWriteAsync(key, JsonSerializer.SerializeToUtf8Bytes(fresh, JsonOptions), ttl, cancellationToken);
        }

        return fresh;
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await cache.RemoveAsync(key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Não dá para "desfazer" a escrita no banco por causa do cache. O TTL limita quanto tempo o dado velho vive.
            logger.LogWarning(ex, "Falha ao invalidar a chave de cache {CacheKey}; o valor expira pelo TTL.", key);
        }
    }

    public async Task<string> GetVersionAsync(string group, CancellationToken cancellationToken)
    {
        var bytes = await TryReadAsync(VersionPrefix + group, "version", cancellationToken);
        return bytes is null ? "0" : System.Text.Encoding.UTF8.GetString(bytes);
    }

    public async Task BumpVersionAsync(string group, CancellationToken cancellationToken)
    {
        var newVersion = Guid.CreateVersion7().ToString("N");
        try
        {
            // Sem expiração: a versão precisa sobreviver mais que as chaves que ela "assina".
            await cache.SetStringAsync(VersionPrefix + group, newVersion, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Falha ao invalidar o grupo de cache {CacheGroup}; as páginas expiram pelo TTL.", group);
        }
    }

    private async Task<byte[]?> TryReadAsync(string key, string area, CancellationToken cancellationToken)
    {
        try
        {
            return await cache.GetAsync(key, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            metrics.CacheLookup(area, "error");
            logger.LogWarning(ex, "Cache indisponível ao ler {CacheKey}; seguindo direto para o banco.", key);
            return null;
        }
    }

    private async Task TryWriteAsync(string key, byte[] payload, TimeSpan ttl, CancellationToken cancellationToken)
    {
        try
        {
            await cache.SetAsync(key, payload, new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = ttl }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Cache indisponível ao gravar {CacheKey}; a resposta segue normalmente.", key);
        }
    }

    private T? TryDeserialize<T>(byte[] payload, string key) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(payload, JsonOptions);
        }
        catch (JsonException ex)
        {
            // Formato antigo após um deploy que mudou o DTO: trata como miss e sobrescreve.
            logger.LogWarning(ex, "Valor em cache incompatível em {CacheKey}; será recarregado do banco.", key);
            return null;
        }
    }

    /// <summary>"game:0199..." → "game". Vira label da métrica: cardinalidade baixa (nunca o id inteiro!).</summary>
    internal static string AreaOf(string key)
    {
        var separator = key.IndexOf(':');
        return separator > 0 ? key[..separator] : key;
    }
}
