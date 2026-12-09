using Fcg.Catalog.Api.Application.Reviews;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Fcg.Catalog.Api.Infrastructure.NoSql;

public sealed class MongoOptions
{
    public const string SectionName = "Mongo";

    /// <summary>Banco lógico deste serviço dentro do MongoDB (database per service também no NoSQL).</summary>
    public string Database { get; init; } = "fcg_catalog";

    public string ReviewsCollection { get; init; } = "game_reviews";
}

public static class NoSqlServiceCollectionExtensions
{
    public static IServiceCollection AddNoSqlPersistence(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<MongoOptions>().Bind(configuration.GetSection(MongoOptions.SectionName));

        var connectionString = configuration.GetConnectionString("Mongo")
            ?? throw new InvalidOperationException("ConnectionStrings:Mongo não configurada (deve vir de um Secret).");

        // MongoClient é SINGLETON: thread-safe e dono do pool de conexões. Um por requisição = pool recriado
        // a cada chamada (latência alta e conexões esgotadas no servidor). Regra documentada pelo próprio driver.
        services.AddSingleton<IMongoClient>(_ =>
        {
            var settings = MongoClientSettings.FromConnectionString(connectionString);
            // Padrão do driver: 30 s procurando um servidor disponível. Numa API, falhar em 5 s é melhor do que
            // segurar a requisição (e a thread) por meio minuto.
            settings.ServerSelectionTimeout = TimeSpan.FromSeconds(5);
            settings.ApplicationName = "fcg-catalog-api"; // aparece em db.currentOp() e nos logs do servidor
            return new MongoClient(settings);
        });

        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<MongoOptions>>().Value;
            return provider.GetRequiredService<IMongoClient>().GetDatabase(options.Database);
        });

        services.AddSingleton(provider =>
        {
            var options = provider.GetRequiredService<IOptions<MongoOptions>>().Value;
            return provider.GetRequiredService<IMongoDatabase>().GetCollection<GameReviewDocument>(options.ReviewsCollection);
        });

        services.AddSingleton<IGameReviewRepository, MongoGameReviewRepository>();
        services.AddHostedService<MongoIndexInitializer>();

        // Fora da readiness: com o Mongo fora, só as AVALIAÇÕES falham; catálogo, compra e biblioteca seguem.
        // Tirar o pod do balanceamento por isso derrubaria funcionalidades que não dependem do Mongo.
        services.AddHealthChecks().AddCheck<MongoHealthCheck>("mongodb", tags: ["nosql"]);

        return services;
    }
}

/// <summary>
/// Cria os índices na subida (createIndexes é idempotente: se já existe igual, não faz nada).
/// Roda em SEGUNDO PLANO com retry: o Mongo pode subir depois da API (Kubernetes não garante ordem) e isso
/// não deve impedir a API de atender o resto do catálogo.
/// </summary>
internal sealed class MongoIndexInitializer(
    IMongoCollection<GameReviewDocument> collection,
    ILogger<MongoIndexInitializer> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var keys = Builders<GameReviewDocument>.IndexKeys;
        var indexes = new[]
        {
            // Regra "uma avaliação por usuário por jogo" garantida pelo BANCO (vale sob concorrência).
            new CreateIndexModel<GameReviewDocument>(
                keys.Ascending(d => d.GameId).Ascending(d => d.UserId),
                new CreateIndexOptions { Name = "ux_game_user", Unique = true }),
            // Listagem: filtra por jogo e ordena da mais recente → índice composto na MESMA ordem da consulta.
            new CreateIndexModel<GameReviewDocument>(
                keys.Ascending(d => d.GameId).Descending(d => d.CreatedAt),
                new CreateIndexOptions { Name = "ix_game_createdAt" })
        };

        var delay = TimeSpan.FromSeconds(2);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await collection.Indexes.CreateManyAsync(indexes, stoppingToken);
                logger.LogInformation("Índices do MongoDB garantidos na coleção {Collection}.", collection.CollectionNamespace);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "MongoDB indisponível ao criar índices; nova tentativa em {Delay}.", delay);
                await Task.Delay(delay, stoppingToken);
                delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 60)); // backoff exponencial com teto
            }
        }
    }
}

/// <summary>Comando "ping" no banco: confirma conexão e autenticação. Aparece em /health.</summary>
internal sealed class MongoHealthCheck(IMongoDatabase database) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await database.RunCommandAsync<BsonDocument>(new BsonDocument("ping", 1), cancellationToken: cancellationToken);
            return HealthCheckResult.Healthy();
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Degraded("MongoDB indisponível: avaliações fora do ar; catálogo e compras seguem.", ex);
        }
    }
}
