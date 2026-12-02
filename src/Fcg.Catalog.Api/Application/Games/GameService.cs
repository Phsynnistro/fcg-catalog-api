using System.Security.Cryptography;
using System.Text;
using Fcg.Catalog.Api.Application.Abstractions;
using Fcg.Catalog.Api.Application.Common;
using Fcg.Catalog.Api.Domain.Games;
using Fcg.Catalog.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Fcg.Catalog.Api.Application.Games;

/// <summary>
/// CRUD de jogos. CRUD simples não precisa de um handler por operação — seria cerimônia.
///
/// Fase 3 — cache-aside com Redis nas LEITURAS públicas (catálogo é lido muito mais do que escrito):
///   leitura: cache → (miss) PostgreSQL → grava no cache com TTL;
///   escrita: PostgreSQL primeiro, DEPOIS invalida o cache (nunca o contrário: invalidar antes abre janela
///            para outra requisição recolocar o valor antigo).
/// </summary>
public sealed class GameService(
    CatalogDbContext db,
    ICatalogCache cache,
    IOptions<CacheOptions> cacheOptions,
    TimeProvider clock,
    ILogger<GameService> logger)
{
    /// <summary>Grupo de versão das páginas da listagem (ver <see cref="ICatalogCache.GetVersionAsync"/>).</summary>
    internal const string ListCacheGroup = "games-list";

    internal static string GameKey(Guid id) => $"game:{id:N}";

    public async Task<PagedResponse<GameResponse>> ListAsync(
        string? search, string? genre, bool includeInactive, int page, int pageSize, CancellationToken cancellationToken)
    {
        (page, pageSize) = Paging.Normalize(page, pageSize);

        if (includeInactive)
        {
            // Visão de Admin (inclui removidos): rara e precisa refletir o estado atual → sem cache.
            return await QueryPageAsync(search, genre, includeInactive, page, pageSize, cancellationToken);
        }

        var version = await cache.GetVersionAsync(ListCacheGroup, cancellationToken);
        var key = $"{ListCacheGroup}:{version}:{HashFilters(search, genre, page, pageSize)}";

        var cached = await cache.GetOrCreateAsync(
            key,
            ct => QueryPageAsync(search, genre, includeInactive: false, page, pageSize, ct)!,
            cacheOptions.Value.GameListTtl,
            cancellationToken);

        return cached!;
    }

    private async Task<PagedResponse<GameResponse>> QueryPageAsync(
        string? search, string? genre, bool includeInactive, int page, int pageSize, CancellationToken cancellationToken)
    {
        var query = db.Games.AsNoTracking();

        if (!includeInactive)
        {
            query = query.Where(g => g.IsActive);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLower();
            query = query.Where(g => g.Title.ToLower().Contains(term));
        }

        if (!string.IsNullOrWhiteSpace(genre))
        {
            var normalizedGenre = genre.Trim().ToLower();
            query = query.Where(g => g.Genre.ToLower() == normalizedGenre);
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(g => g.Title)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(g => new GameResponse(g.Id, g.Title, g.Description, g.Genre, g.Price, g.ReleaseDate, g.IsActive, g.CreatedAt, g.UpdatedAt))
            .ToListAsync(cancellationToken);

        return new PagedResponse<GameResponse>(items, page, pageSize, total);
    }

    public async Task<Result<GameResponse>> GetByIdAsync(Guid id, CancellationToken cancellationToken)
    {
        var response = await cache.GetOrCreateAsync(
            GameKey(id),
            async ct => (await db.Games.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct))?.ToResponse(),
            cacheOptions.Value.GameTtl,
            cancellationToken);

        // "Não encontrado" não é cacheado (o factory devolve null): um jogo criado em seguida aparece na hora.
        return response is null ? GameErrors.NotFound(id) : response;
    }

    public async Task<Result<GameResponse>> CreateAsync(GameRequest request, CancellationToken cancellationToken)
    {
        if (request.Validate() is { } validationError)
        {
            return validationError;
        }

        var game = Game.Create(request.Title, request.Description ?? string.Empty, request.Genre, request.Price, request.ReleaseDate, clock);
        db.Games.Add(game);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return GameErrors.TitleAlreadyExists;
        }

        await cache.BumpVersionAsync(ListCacheGroup, cancellationToken); // novo jogo muda as páginas da listagem

        logger.LogInformation("Jogo {GameId} criado: {Title}.", game.Id, game.Title);
        return game.ToResponse();
    }

    public async Task<Result<GameResponse>> UpdateAsync(Guid id, GameRequest request, CancellationToken cancellationToken)
    {
        if (request.Validate() is { } validationError)
        {
            return validationError;
        }

        var game = await db.Games.FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (game is null)
        {
            return GameErrors.NotFound(id);
        }

        game.Update(request.Title, request.Description ?? string.Empty, request.Genre, request.Price, request.ReleaseDate, clock);

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return GameErrors.TitleAlreadyExists;
        }

        await InvalidateAsync(id, cancellationToken);
        return game.ToResponse();
    }

    public async Task<Result> DeactivateAsync(Guid id, CancellationToken cancellationToken)
    {
        var game = await db.Games.FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (game is null)
        {
            return GameErrors.NotFound(id);
        }

        game.Deactivate(clock);
        await db.SaveChangesAsync(cancellationToken);
        await InvalidateAsync(id, cancellationToken);

        logger.LogInformation("Jogo {GameId} removido do catálogo (soft delete).", id);
        return Result.Success();
    }

    private async Task InvalidateAsync(Guid id, CancellationToken cancellationToken)
    {
        await cache.RemoveAsync(GameKey(id), cancellationToken);
        await cache.BumpVersionAsync(ListCacheGroup, cancellationToken);
    }

    /// <summary>
    /// Filtros → hash curto e estável. A busca é texto livre do usuário: usá-la crua na chave deixaria
    /// chaves enormes e com caracteres arbitrários. Normaliza antes (trim + minúsculas) para "RPG" e " rpg" baterem.
    /// </summary>
    internal static string HashFilters(string? search, string? genre, int page, int pageSize)
    {
        var raw = $"{search?.Trim().ToLowerInvariant()}|{genre?.Trim().ToLowerInvariant()}|{page}|{pageSize}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))[..32];
    }
}
