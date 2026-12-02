using Fcg.Catalog.Api.Application.Abstractions;
using Fcg.Catalog.Api.Application.Common;
using Fcg.Catalog.Api.Domain.Reviews;
using Fcg.Catalog.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Fcg.Catalog.Api.Application.Reviews;

/// <summary>
/// Casos de uso de avaliações — o ponto onde a PERSISTÊNCIA POLIGLOTA aparece:
///   - PostgreSQL (fonte da verdade transacional): o jogo existe? o usuário COMPROU o jogo (biblioteca)?
///   - MongoDB: o documento da avaliação e a agregação das notas;
///   - Redis: o resumo das notas (consulta onerosa e muito lida).
///
/// Não há transação distribuída entre Postgres e Mongo — e nem precisa: a escrita acontece em UM banco só
/// (Mongo); o Postgres é apenas consultado para autorizar. Se o jogo for desativado depois, a avaliação
/// continua lá (é histórico), só deixa de aparecer pela vitrine.
/// </summary>
public sealed class ReviewService(
    CatalogDbContext db,
    IGameReviewRepository reviews,
    ICatalogCache cache,
    IOptions<CacheOptions> cacheOptions,
    TimeProvider clock,
    ILogger<ReviewService> logger)
{
    internal static string SummaryKey(Guid gameId) => $"review-summary:{gameId:N}";

    /// <summary>PUT idempotente: cria a avaliação do usuário ou substitui a existente. Created indica 201 vs 200.</summary>
    public async Task<Result<(ReviewResponse Review, bool Created)>> UpsertMineAsync(
        Guid gameId, Guid userId, string authorName, ReviewRequest request, CancellationToken cancellationToken)
    {
        if (request.Validate() is { } validationError)
        {
            return validationError;
        }

        var gameIsActive = await db.Games.AsNoTracking().AnyAsync(g => g.Id == gameId && g.IsActive, cancellationToken);
        if (!gameIsActive)
        {
            return ReviewErrors.GameNotFound(gameId);
        }

        // Regra de negócio que CRUZA bancos: só avalia quem tem o jogo na biblioteca (PostgreSQL).
        var ownsGame = await db.Library.AsNoTracking().AnyAsync(l => l.UserId == userId && l.GameId == gameId, cancellationToken);
        if (!ownsGame)
        {
            return ReviewErrors.NotOwned;
        }

        var review = await reviews.FindAsync(gameId, userId, cancellationToken);
        var created = review is null;

        if (review is null)
        {
            review = GameReview.Create(gameId, userId, authorName, request.Rating, request.Comment, request.Tags, request.HoursPlayed, clock);
        }
        else
        {
            review.Edit(request.Rating, request.Comment, request.Tags, request.HoursPlayed, clock);
        }

        if (!await reviews.TrySaveAsync(review, cancellationToken))
        {
            // Duas primeiras avaliações simultâneas do mesmo usuário: o índice único do Mongo barrou a segunda.
            return ReviewErrors.ConcurrentWrite;
        }

        await cache.RemoveAsync(SummaryKey(gameId), cancellationToken);
        logger.LogInformation("Avaliação {ReviewId} do jogo {GameId} {Action} (nota {Rating}).",
            review.Id, gameId, created ? "criada" : "atualizada", review.Rating);

        return (review.ToResponse(), created);
    }

    public async Task<Result> DeleteMineAsync(Guid gameId, Guid userId, CancellationToken cancellationToken)
    {
        if (!await reviews.DeleteAsync(gameId, userId, cancellationToken))
        {
            return ReviewErrors.NotFound;
        }

        await cache.RemoveAsync(SummaryKey(gameId), cancellationToken);
        return Result.Success();
    }

    public async Task<PagedResponse<ReviewResponse>> ListAsync(Guid gameId, int page, int pageSize, CancellationToken cancellationToken)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);
        var (items, total) = await reviews.ListByGameAsync(gameId, page, pageSize, cancellationToken);

        return new PagedResponse<ReviewResponse>(items.Select(r => r.ToResponse()).ToList(), page, pageSize, (int)total);
    }

    public async Task<ReviewSummaryResponse> GetSummaryAsync(Guid gameId, CancellationToken cancellationToken)
    {
        var summary = await cache.GetOrCreateAsync(
            SummaryKey(gameId),
            async ct => Summarize(gameId, await reviews.CountByRatingAsync(gameId, ct)),
            cacheOptions.Value.ReviewSummaryTtl,
            cancellationToken);

        return summary!;
    }

    /// <summary>
    /// O banco devolve no máximo 5 linhas (uma por nota); a média sai delas sem reler as avaliações.
    /// Notas sem avaliação aparecem com 0 para o front desenhar o gráfico sem "buracos".
    /// </summary>
    internal static ReviewSummaryResponse Summarize(Guid gameId, IReadOnlyDictionary<int, long> countByRating)
    {
        var distribution = Enumerable.Range(GameReview.MinRating, GameReview.MaxRating - GameReview.MinRating + 1)
            .ToDictionary(rating => rating, rating => countByRating.GetValueOrDefault(rating));

        var total = distribution.Values.Sum();
        var average = total == 0 ? 0 : Math.Round(distribution.Sum(kv => kv.Key * kv.Value) / (double)total, 2);

        return new ReviewSummaryResponse(gameId, total, average, distribution);
    }
}
