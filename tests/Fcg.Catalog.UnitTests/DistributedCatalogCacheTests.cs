using Fcg.Catalog.Api.Application.Games;
using Fcg.Catalog.Api.Infrastructure.Caching;
using Fcg.Catalog.Api.Infrastructure.Observability;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Fcg.Catalog.UnitTests;

/// <summary>
/// O comportamento do cache-aside testado contra MemoryDistributedCache (mesma interface do Redis).
/// O que importa provar: hit não vai ao banco, invalidação funciona e Redis fora do ar NÃO derruba a leitura.
/// </summary>
public sealed class DistributedCatalogCacheTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(1);

    private sealed record Sample(string Name);

    [Fact]
    public async Task GetOrCreate_SegundaLeitura_NaoExecutaFactory()
    {
        var cache = CreateCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        var calls = 0;

        Task<Sample?> Factory(CancellationToken _) { calls++; return Task.FromResult<Sample?>(new Sample("jogo")); }

        var first = await cache.GetOrCreateAsync("game:1", Factory, Ttl, CancellationToken.None);
        var second = await cache.GetOrCreateAsync("game:1", Factory, Ttl, CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.Equal(first, second);
    }

    [Fact]
    public async Task GetOrCreate_ResultadoNulo_NaoEhCacheado()
    {
        var cache = CreateCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        var calls = 0;

        Task<Sample?> Factory(CancellationToken _) { calls++; return Task.FromResult<Sample?>(null); }

        await cache.GetOrCreateAsync("game:404", Factory, Ttl, CancellationToken.None);
        await cache.GetOrCreateAsync("game:404", Factory, Ttl, CancellationToken.None);

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Remove_ForcaNovaLeituraDoBanco()
    {
        var cache = CreateCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));
        var calls = 0;

        Task<Sample?> Factory(CancellationToken _) { calls++; return Task.FromResult<Sample?>(new Sample($"v{calls}")); }

        await cache.GetOrCreateAsync("game:1", Factory, Ttl, CancellationToken.None);
        await cache.RemoveAsync("game:1", CancellationToken.None);
        var reloaded = await cache.GetOrCreateAsync("game:1", Factory, Ttl, CancellationToken.None);

        Assert.Equal("v2", reloaded!.Name);
    }

    [Fact]
    public async Task BumpVersion_MudaAVersaoDoGrupo()
    {
        var cache = CreateCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())));

        var before = await cache.GetVersionAsync("games-list", CancellationToken.None);
        await cache.BumpVersionAsync("games-list", CancellationToken.None);
        var after = await cache.GetVersionAsync("games-list", CancellationToken.None);

        Assert.Equal("0", before);
        Assert.NotEqual(before, after);
    }

    [Fact]
    public async Task RedisForaDoAr_DegradaParaOBancoSemLancarExcecao()
    {
        var cache = CreateCache(new BrokenDistributedCache());

        var value = await cache.GetOrCreateAsync("game:1", _ => Task.FromResult<Sample?>(new Sample("do banco")), Ttl, CancellationToken.None);
        await cache.RemoveAsync("game:1", CancellationToken.None);
        await cache.BumpVersionAsync("games-list", CancellationToken.None);

        Assert.Equal("do banco", value!.Name);
        Assert.Equal("0", await cache.GetVersionAsync("games-list", CancellationToken.None));
    }

    [Theory]
    [InlineData("game:0199abc", "game")]
    [InlineData("games-list:v1:abc", "games-list")]
    [InlineData("semarea", "semarea")]
    public void AreaOf_UsaSoOPrefixo_ParaManterCardinalidadeBaixa(string key, string expected) =>
        Assert.Equal(expected, DistributedCatalogCache.AreaOf(key));

    [Fact]
    public void HashFilters_NormalizaCaixaEEspacos()
    {
        Assert.Equal(GameService.HashFilters(" Zelda ", "RPG", 1, 20), GameService.HashFilters("zelda", "rpg", 1, 20));
        Assert.NotEqual(GameService.HashFilters("zelda", "rpg", 1, 20), GameService.HashFilters("zelda", "rpg", 2, 20));
    }

    private static DistributedCatalogCache CreateCache(IDistributedCache inner)
    {
        var metrics = new CatalogMetrics(new ServiceCollection().AddMetrics().BuildServiceProvider()
            .GetRequiredService<System.Diagnostics.Metrics.IMeterFactory>());
        return new DistributedCatalogCache(inner, metrics, NullLogger<DistributedCatalogCache>.Instance);
    }

    /// <summary>Simula o Redis indisponível: toda operação lança, como o StackExchange.Redis com FailFast.</summary>
    private sealed class BrokenDistributedCache : IDistributedCache
    {
        private static Exception Down() => new InvalidOperationException("Redis fora do ar (simulado)");

        public byte[]? Get(string key) => throw Down();
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => throw Down();
        public void Refresh(string key) => throw Down();
        public Task RefreshAsync(string key, CancellationToken token = default) => throw Down();
        public void Remove(string key) => throw Down();
        public Task RemoveAsync(string key, CancellationToken token = default) => throw Down();
        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => throw Down();
        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) => throw Down();
    }
}
