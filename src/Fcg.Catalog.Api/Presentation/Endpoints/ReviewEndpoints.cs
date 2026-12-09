using System.Security.Claims;
using Fcg.Catalog.Api.Application.Common;
using Fcg.Catalog.Api.Application.Reviews;
using Fcg.Catalog.Api.Infrastructure.Security;

namespace Fcg.Catalog.Api.Presentation.Endpoints;

/// <summary>
/// Avaliações de jogos (Fase 3 — MongoDB + Redis).
///
/// "/reviews/me" em vez de "/reviews/{reviewId}" para escrita: o usuário só mexe na PRÓPRIA avaliação, e o
/// dono vem do token (claim "sub"), nunca da URL. Isso elimina por construção o IDOR ("editar a avaliação
/// de outra pessoa trocando o id").
/// </summary>
public static class ReviewEndpoints
{
    public static IEndpointRouteBuilder MapReviewEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/games/{gameId:guid}/reviews").WithTags("Reviews");

        group.MapGet("", ListAsync)
            .AllowAnonymous()
            .WithName("ListGameReviews")
            .WithSummary("Avaliações do jogo, mais recentes primeiro (MongoDB)")
            .Produces<PagedResponse<ReviewResponse>>();

        group.MapGet("/summary", GetSummaryAsync)
            .AllowAnonymous()
            .WithName("GetGameReviewSummary")
            .WithSummary("Média e distribuição das notas (agregação no MongoDB, resultado em cache no Redis)")
            .Produces<ReviewSummaryResponse>();

        group.MapPut("/me", UpsertMineAsync)
            .RequireAuthorization()
            .WithName("UpsertMyGameReview")
            .WithSummary("Cria ou substitui a SUA avaliação (exige o jogo na biblioteca)")
            .Produces<ReviewResponse>()
            .Produces<ReviewResponse>(StatusCodes.Status201Created)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapDelete("/me", DeleteMineAsync)
            .RequireAuthorization()
            .WithName("DeleteMyGameReview")
            .WithSummary("Remove a SUA avaliação")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound);

        return app;
    }

    private static async Task<IResult> ListAsync(
        Guid gameId, ReviewService service, CancellationToken cancellationToken, int page = 1, int pageSize = 20) =>
        Results.Ok(await service.ListAsync(gameId, page, pageSize, cancellationToken));

    private static async Task<IResult> GetSummaryAsync(Guid gameId, ReviewService service, CancellationToken cancellationToken) =>
        Results.Ok(await service.GetSummaryAsync(gameId, cancellationToken));

    private static async Task<IResult> UpsertMineAsync(
        Guid gameId, ReviewRequest request, ClaimsPrincipal user, ReviewService service, CancellationToken cancellationToken)
    {
        var authorName = user.FindFirst(FcgClaims.Name)?.Value ?? string.Empty;
        var result = await service.UpsertMineAsync(gameId, user.GetUserId(), authorName, request, cancellationToken);

        if (!result.IsSuccess)
        {
            return result.Error!.ToProblem();
        }

        var (review, created) = result.Value;
        return created
            ? Results.Created($"/api/games/{gameId}/reviews/me", review)
            : Results.Ok(review);
    }

    private static async Task<IResult> DeleteMineAsync(
        Guid gameId, ClaimsPrincipal user, ReviewService service, CancellationToken cancellationToken)
    {
        var result = await service.DeleteMineAsync(gameId, user.GetUserId(), cancellationToken);
        return result.IsSuccess ? Results.NoContent() : result.Error!.ToProblem();
    }
}
