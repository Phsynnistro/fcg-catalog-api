using Fcg.Catalog.Api.Application.Reviews;
using Fcg.Catalog.Api.Domain.Reviews;
using MongoDB.Driver;

namespace Fcg.Catalog.Api.Infrastructure.NoSql;

/// <summary>Adaptador MongoDB da porta <see cref="IGameReviewRepository"/> (driver oficial MongoDB.Driver 3.x).</summary>
internal sealed class MongoGameReviewRepository(IMongoCollection<GameReviewDocument> collection) : IGameReviewRepository
{
    private static readonly FilterDefinitionBuilder<GameReviewDocument> Filter = Builders<GameReviewDocument>.Filter;

    public async Task<GameReview?> FindAsync(Guid gameId, Guid userId, CancellationToken cancellationToken)
    {
        var document = await collection
            .Find(Filter.Eq(d => d.GameId, gameId) & Filter.Eq(d => d.UserId, userId)) // usa o índice único (gameId, userId)
            .FirstOrDefaultAsync(cancellationToken);

        return document?.ToDomain();
    }

    public async Task<bool> TrySaveAsync(GameReview review, CancellationToken cancellationToken)
    {
        try
        {
            // ReplaceOne + IsUpsert: "grave este documento inteiro com este _id" — insere se não existir.
            // Um comando só (atômico no documento), sem ler-modificar-gravar no banco.
            await collection.ReplaceOneAsync(
                Filter.Eq(d => d.Id, review.Id),
                GameReviewDocument.FromDomain(review),
                new ReplaceOptions { IsUpsert = true },
                cancellationToken);

            return true;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return false; // índice único (gameId, userId) violado
        }
    }

    public async Task<bool> DeleteAsync(Guid gameId, Guid userId, CancellationToken cancellationToken)
    {
        var result = await collection.DeleteOneAsync(
            Filter.Eq(d => d.GameId, gameId) & Filter.Eq(d => d.UserId, userId), cancellationToken);

        return result.DeletedCount > 0;
    }

    public async Task<(IReadOnlyList<GameReview> Items, long Total)> ListByGameAsync(
        Guid gameId, int page, int pageSize, CancellationToken cancellationToken)
    {
        var filter = Filter.Eq(d => d.GameId, gameId);

        var total = await collection.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        var documents = await collection.Find(filter)
            .SortByDescending(d => d.CreatedAt) // índice (gameId, createdAt desc) atende filtro + ordenação
            .Skip((page - 1) * pageSize)
            .Limit(pageSize)
            .ToListAsync(cancellationToken);

        return (documents.Select(d => d.ToDomain()).ToList(), total);
    }

    public async Task<IReadOnlyDictionary<int, long>> CountByRatingAsync(Guid gameId, CancellationToken cancellationToken)
    {
        // Pipeline de agregação executado NO servidor:
        //   [ { $match: { gameId } }, { $group: { _id: "$rating", count: { $sum: 1 } } } ]
        // Trafegam no máximo 5 linhas pela rede, não milhares de avaliações.
        var buckets = await collection.Aggregate()
            .Match(d => d.GameId == gameId)
            .Group(d => d.Rating, group => new { Rating = group.Key, Count = group.LongCount() })
            .ToListAsync(cancellationToken);

        return buckets.ToDictionary(b => b.Rating, b => b.Count);
    }
}
