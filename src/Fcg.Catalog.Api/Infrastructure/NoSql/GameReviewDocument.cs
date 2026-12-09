using Fcg.Catalog.Api.Domain.Reviews;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace Fcg.Catalog.Api.Infrastructure.NoSql;

/// <summary>
/// Modelo de PERSISTÊNCIA da avaliação (como o documento fica no MongoDB). Separado da entidade de domínio:
/// o domínio guarda regras; este tipo guarda o formato do documento (nomes curtos em camelCase, Guid padrão).
///
/// Exemplo de documento na coleção "game_reviews":
/// {
///   "_id": UUID("0199..."), "schemaVersion": 1,
///   "gameId": UUID("..."), "userId": UUID("..."), "authorName": "Ana",
///   "rating": 5, "comment": "Excelente!", "tags": ["coop", "historia"],
///   "hoursPlayed": 42,                       ← ausente quando o jogador não informa (schema flexível)
///   "createdAt": ISODate("2026-12-02T14:00:00Z")
/// }
/// </summary>
internal sealed class GameReviewDocument
{
    /// <summary>
    /// Versão do FORMATO do documento. Sem schema imposto pelo banco, a aplicação é quem evolui o formato:
    /// se um campo mudar, documentos antigos (v1) e novos (v2) convivem e o mapeamento sabe ler os dois.
    /// </summary>
    public const int CurrentSchemaVersion = 1;

    // GuidRepresentation.Standard = UUID binário subtipo 4 (o padrão interoperável). O driver 3.x exige
    // declarar isso explicitamente; sem a declaração, serializar um Guid lança exceção.
    [BsonId, BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid Id { get; set; }

    [BsonElement("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [BsonElement("gameId"), BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid GameId { get; set; }

    [BsonElement("userId"), BsonGuidRepresentation(GuidRepresentation.Standard)]
    public Guid UserId { get; set; }

    [BsonElement("authorName")]
    public string AuthorName { get; set; } = string.Empty;

    [BsonElement("rating")]
    public int Rating { get; set; }

    [BsonElement("comment")]
    public string Comment { get; set; } = string.Empty;

    [BsonElement("tags")]
    public List<string> Tags { get; set; } = [];

    [BsonElement("hoursPlayed"), BsonIgnoreIfNull]
    public int? HoursPlayed { get; set; }

    [BsonElement("createdAt"), BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
    public DateTime CreatedAt { get; set; }

    [BsonElement("updatedAt"), BsonIgnoreIfNull, BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
    public DateTime? UpdatedAt { get; set; }

    /// <summary>Campos que não conhecemos (de versões futuras) são preservados em vez de causar erro na leitura.</summary>
    [BsonExtraElements]
    public BsonDocument? ExtraElements { get; set; }

    public static GameReviewDocument FromDomain(GameReview review) => new()
    {
        Id = review.Id,
        GameId = review.GameId,
        UserId = review.UserId,
        AuthorName = review.AuthorName,
        Rating = review.Rating,
        Comment = review.Comment,
        Tags = [.. review.Tags],
        HoursPlayed = review.HoursPlayed,
        CreatedAt = review.CreatedAt,
        UpdatedAt = review.UpdatedAt
    };

    public GameReview ToDomain() => GameReview.Restore(
        Id, GameId, UserId, AuthorName, Rating, Comment, Tags, HoursPlayed, CreatedAt, UpdatedAt);
}
