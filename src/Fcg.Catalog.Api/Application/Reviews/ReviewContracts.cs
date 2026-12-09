using Fcg.Catalog.Api.Application.Common;
using Fcg.Catalog.Api.Domain.Reviews;

namespace Fcg.Catalog.Api.Application.Reviews;

public sealed record ReviewRequest(int Rating, string? Comment, IReadOnlyList<string>? Tags, int? HoursPlayed);

/// <summary>Sem UserId na resposta pública: o id interno do usuário não precisa sair para qualquer visitante.</summary>
public sealed record ReviewResponse(
    Guid Id,
    Guid GameId,
    string AuthorName,
    int Rating,
    string Comment,
    IReadOnlyList<string> Tags,
    int? HoursPlayed,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

/// <summary>Resultado da agregação no MongoDB. Distribution: nota (1–5) → quantidade.</summary>
public sealed record ReviewSummaryResponse(
    Guid GameId,
    long TotalReviews,
    double AverageRating,
    IReadOnlyDictionary<int, long> Distribution);

public static class ReviewErrors
{
    public static Error GameNotFound(Guid gameId) =>
        Error.NotFound("reviews.game_not_found", $"Jogo {gameId} não encontrado no catálogo.");

    public static readonly Error NotOwned =
        Error.Forbidden("reviews.not_owned", "Só quem tem o jogo na biblioteca pode avaliá-lo.");

    public static readonly Error NotFound =
        Error.NotFound("reviews.not_found", "Você ainda não avaliou este jogo.");

    public static readonly Error ConcurrentWrite =
        Error.Conflict("reviews.concurrent_write", "Sua avaliação acabou de ser gravada por outra requisição. Tente novamente.");
}

public static class ReviewMappings
{
    public static ReviewResponse ToResponse(this GameReview review) => new(
        review.Id, review.GameId, review.AuthorName, review.Rating, review.Comment,
        review.Tags, review.HoursPlayed, review.CreatedAt, review.UpdatedAt);

    /// <summary>Validação de ENTRADA (400 com todos os campos). O domínio revalida as invariantes (defesa em profundidade).</summary>
    public static Error? Validate(this ReviewRequest request)
    {
        var tags = GameReview.NormalizeTags(request.Tags);

        return new ValidationBuilder()
            .AddIf(request.Rating is < GameReview.MinRating or > GameReview.MaxRating, "rating",
                $"A nota deve estar entre {GameReview.MinRating} e {GameReview.MaxRating}.")
            .AddIf(request.Comment?.Trim().Length > GameReview.CommentMaxLength, "comment",
                $"O comentário deve ter até {GameReview.CommentMaxLength} caracteres.")
            .AddIf(tags.Count > GameReview.MaxTags, "tags", $"Use até {GameReview.MaxTags} tags.")
            .AddIf(tags.Any(tag => tag.Length > GameReview.TagMaxLength), "tags",
                $"Cada tag deve ter até {GameReview.TagMaxLength} caracteres.")
            .AddIf(request.HoursPlayed is < 0 or > GameReview.MaxHoursPlayed, "hoursPlayed",
                $"Horas jogadas devem estar entre 0 e {GameReview.MaxHoursPlayed}.")
            .Build();
    }
}
