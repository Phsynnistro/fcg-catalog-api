namespace Fcg.Catalog.Api.Application.Common;

/// <summary>
/// TTLs do cache (seção "Cache" do appsettings/ConfigMap). O TTL é a REDE DE SEGURANÇA da invalidação:
/// se uma invalidação falhar (Redis instável, corrida entre leitura e escrita), o dado velho vive no máximo isto.
/// </summary>
public sealed class CacheOptions
{
    public const string SectionName = "Cache";

    /// <summary>Detalhe de um jogo: muda raramente e é invalidado na escrita → TTL longo.</summary>
    public int GameTtlSeconds { get; init; } = 300;

    /// <summary>Páginas da listagem/busca: muitas combinações de filtros → TTL curto para limitar memória.</summary>
    public int GameListTtlSeconds { get; init; } = 60;

    /// <summary>Resumo das avaliações (agregação no MongoDB): consulta onerosa, invalidada a cada nova avaliação.</summary>
    public int ReviewSummaryTtlSeconds { get; init; } = 120;

    public TimeSpan GameTtl => TimeSpan.FromSeconds(GameTtlSeconds);
    public TimeSpan GameListTtl => TimeSpan.FromSeconds(GameListTtlSeconds);
    public TimeSpan ReviewSummaryTtl => TimeSpan.FromSeconds(ReviewSummaryTtlSeconds);
}
