using Fcg.Catalog.Api.Domain.Reviews;

namespace Fcg.Catalog.Api.Application.Reviews;

/// <summary>
/// Porta de persistência das avaliações. Diferente do resto do Catalog (que usa o DbContext direto,
/// ADR-0009), aqui existe uma interface porque o armazenamento é OUTRO banco (MongoDB): a aplicação
/// fala "salvar avaliação"/"resumir notas", e só o adaptador sabe que isso vira ReplaceOne e $group.
/// É também o que permite testar o ReviewService sem MongoDB.
/// </summary>
public interface IGameReviewRepository
{
    Task<GameReview?> FindAsync(Guid gameId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Insere ou substitui (upsert pelo Id). Retorna false se violar a unicidade (jogo, usuário).</summary>
    Task<bool> TrySaveAsync(GameReview review, CancellationToken cancellationToken);

    Task<bool> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken);

    Task<(IReadOnlyList<GameReview> Items, long Total)> ListByGameAsync(
        Guid gameId, int page, int pageSize, CancellationToken cancellationToken);

    /// <summary>Quantidade de avaliações por nota (1–5) — calculada NO banco (pipeline de agregação).</summary>
    Task<IReadOnlyDictionary<int, long>> CountByRatingAsync(Guid gameId, CancellationToken cancellationToken);
}
