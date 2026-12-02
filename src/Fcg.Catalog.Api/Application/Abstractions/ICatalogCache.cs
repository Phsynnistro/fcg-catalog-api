namespace Fcg.Catalog.Api.Application.Abstractions;

/// <summary>
/// Porta de cache usada pela camada de aplicação (padrão cache-aside).
///
/// A aplicação decide O QUE cachear e POR QUANTO TEMPO (staleness aceitável é regra de negócio);
/// a infraestrutura decide COMO (Redis via IDistributedCache, serialização, tolerância a falhas).
///
/// Contrato importante: cache é OTIMIZAÇÃO, nunca fonte da verdade. Se o Redis cair, as implementações
/// devem degradar para o banco (miss), nunca derrubar a requisição.
/// </summary>
public interface ICatalogCache
{
    /// <summary>
    /// Cache-aside: tenta o cache; em miss executa <paramref name="factory"/> (banco) e grava o resultado.
    /// Resultado null (ex.: "não encontrado") NÃO é cacheado.
    /// </summary>
    Task<T?> GetOrCreateAsync<T>(string key, Func<CancellationToken, Task<T?>> factory, TimeSpan ttl, CancellationToken cancellationToken)
        where T : class;

    /// <summary>Invalida uma chave (chamado DEPOIS de o banco confirmar a escrita).</summary>
    Task RemoveAsync(string key, CancellationToken cancellationToken);

    /// <summary>
    /// Versão atual de um "grupo" de chaves. Usada para invalidar MUITAS chaves de uma vez sem varrer o Redis
    /// (KEYS/SCAN em produção é caro): a versão entra no nome da chave; trocar a versão torna as antigas órfãs,
    /// e elas expiram sozinhas pelo TTL.
    /// </summary>
    Task<string> GetVersionAsync(string group, CancellationToken cancellationToken);

    /// <summary>Gera uma nova versão para o grupo (invalidação em massa).</summary>
    Task BumpVersionAsync(string group, CancellationToken cancellationToken);
}
