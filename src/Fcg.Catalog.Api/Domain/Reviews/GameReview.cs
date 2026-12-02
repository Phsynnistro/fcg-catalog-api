using Fcg.Catalog.Api.Domain.Common;

namespace Fcg.Catalog.Api.Domain.Reviews;

/// <summary>
/// Avaliação de um jogo feita por um jogador (Fase 3 — persistida no MongoDB).
///
/// Repare: a entidade NÃO conhece o MongoDB (nenhum atributo [Bson*] aqui). O mapeamento para documento
/// fica na infraestrutura (GameReviewDocument). Trocar Mongo por DynamoDB não toca nesta classe.
///
/// Invariantes: nota de 1 a 5; comentário até 2.000 caracteres; até 5 tags curtas e sem repetição;
/// uma avaliação por (jogo, usuário) — esta última é garantida por índice único no banco, porque só o
/// banco consegue garantir unicidade sob concorrência.
/// </summary>
public sealed class GameReview
{
    public const int MinRating = 1;
    public const int MaxRating = 5;
    public const int CommentMaxLength = 2_000;
    public const int MaxTags = 5;
    public const int TagMaxLength = 30;
    public const int MaxHoursPlayed = 100_000;

    private GameReview()
    {
    }

    public Guid Id { get; private set; }
    public Guid GameId { get; private set; }
    public Guid UserId { get; private set; }

    /// <summary>
    /// Nome exibido, COPIADO do token no momento da avaliação (desnormalização típica de documento):
    /// a listagem não precisa consultar o UsersAPI. Custo: se o usuário mudar de nome, avaliações antigas
    /// mantêm o nome antigo — aceitável para um rótulo de exibição.
    /// </summary>
    public string AuthorName { get; private set; } = string.Empty;

    public int Rating { get; private set; }
    public string Comment { get; private set; } = string.Empty;
    public IReadOnlyList<string> Tags { get; private set; } = [];

    /// <summary>Campo OPCIONAL: muitos documentos não o terão. Em tabela relacional seria uma coluna quase toda NULL.</summary>
    public int? HoursPlayed { get; private set; }

    public DateTime CreatedAt { get; private set; }
    public DateTime? UpdatedAt { get; private set; }

    public static GameReview Create(
        Guid gameId, Guid userId, string authorName, int rating, string? comment,
        IEnumerable<string>? tags, int? hoursPlayed, TimeProvider clock)
    {
        if (gameId == Guid.Empty || userId == Guid.Empty)
        {
            throw new DomainException("Avaliação precisa de jogo e usuário.");
        }

        var review = new GameReview
        {
            Id = Guid.CreateVersion7(),
            GameId = gameId,
            UserId = userId,
            AuthorName = string.IsNullOrWhiteSpace(authorName) ? "Jogador" : authorName.Trim(),
            CreatedAt = clock.GetUtcNow().UtcDateTime
        };

        review.Apply(rating, comment, tags, hoursPlayed);
        return review;
    }

    public void Edit(int rating, string? comment, IEnumerable<string>? tags, int? hoursPlayed, TimeProvider clock)
    {
        Apply(rating, comment, tags, hoursPlayed);
        UpdatedAt = clock.GetUtcNow().UtcDateTime;
    }

    /// <summary>
    /// Reidrata a partir do banco SEM revalidar: o dado já foi validado quando entrou. Revalidar aqui faria
    /// uma regra nova (ex.: comentário menor) "quebrar" a leitura de documentos antigos.
    /// </summary>
    public static GameReview Restore(
        Guid id, Guid gameId, Guid userId, string authorName, int rating, string comment,
        IReadOnlyList<string> tags, int? hoursPlayed, DateTime createdAt, DateTime? updatedAt) => new()
    {
        Id = id,
        GameId = gameId,
        UserId = userId,
        AuthorName = authorName,
        Rating = rating,
        Comment = comment,
        Tags = tags,
        HoursPlayed = hoursPlayed,
        CreatedAt = createdAt,
        UpdatedAt = updatedAt
    };

    /// <summary>Normaliza tags: trim, minúsculas, sem vazias e sem repetidas ("RPG", " rpg " → "rpg").</summary>
    public static IReadOnlyList<string> NormalizeTags(IEnumerable<string>? tags) =>
        (tags ?? [])
            .Select(tag => tag?.Trim().ToLowerInvariant() ?? string.Empty)
            .Where(tag => tag.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private void Apply(int rating, string? comment, IEnumerable<string>? tags, int? hoursPlayed)
    {
        if (rating is < MinRating or > MaxRating)
        {
            throw new DomainException($"A nota deve estar entre {MinRating} e {MaxRating}.");
        }

        var normalizedComment = comment?.Trim() ?? string.Empty;
        if (normalizedComment.Length > CommentMaxLength)
        {
            throw new DomainException($"O comentário deve ter até {CommentMaxLength} caracteres.");
        }

        var normalizedTags = NormalizeTags(tags);
        if (normalizedTags.Count > MaxTags || normalizedTags.Any(tag => tag.Length > TagMaxLength))
        {
            throw new DomainException($"Use até {MaxTags} tags de até {TagMaxLength} caracteres.");
        }

        if (hoursPlayed is < 0 or > MaxHoursPlayed)
        {
            throw new DomainException($"Horas jogadas devem estar entre 0 e {MaxHoursPlayed}.");
        }

        Rating = rating;
        Comment = normalizedComment;
        Tags = normalizedTags;
        HoursPlayed = hoursPlayed;
    }
}
