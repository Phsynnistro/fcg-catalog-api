using Fcg.Catalog.Api.Application.Reviews;
using Fcg.Catalog.Api.Domain.Common;
using Fcg.Catalog.Api.Domain.Reviews;

namespace Fcg.Catalog.UnitTests;

public sealed class GameReviewTests
{
    private readonly FixedTimeProvider _clock = new();
    private static readonly Guid GameId = Guid.CreateVersion7();
    private static readonly Guid UserId = Guid.CreateVersion7();

    [Fact]
    public void Create_NormalizaComentarioTagsENomeVazio()
    {
        var review = GameReview.Create(GameId, UserId, "  ", 5, "  Ótimo!  ", ["RPG", " rpg ", "", "Coop"], null, _clock);

        Assert.Equal("Jogador", review.AuthorName);
        Assert.Equal("Ótimo!", review.Comment);
        Assert.Equal(["rpg", "coop"], review.Tags);
        Assert.Null(review.HoursPlayed);
        Assert.Null(review.UpdatedAt);
        Assert.Equal(FixedTimeProvider.Default.UtcDateTime, review.CreatedAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Create_NotaForaDaFaixa_LancaDomainException(int rating) =>
        Assert.Throws<DomainException>(() => GameReview.Create(GameId, UserId, "Ana", rating, null, null, null, _clock));

    [Fact]
    public void Create_MaisTagsQueOLimite_LancaDomainException() =>
        Assert.Throws<DomainException>(() =>
            GameReview.Create(GameId, UserId, "Ana", 4, null, ["a", "b", "c", "d", "e", "f"], null, _clock));

    [Fact]
    public void Edit_MantemIdentidadeEMarcaAtualizacao()
    {
        var review = GameReview.Create(GameId, UserId, "Ana", 3, "ok", null, 10, _clock);
        var later = new FixedTimeProvider(FixedTimeProvider.Default.AddDays(1));

        review.Edit(5, "mudei de ideia", ["coop"], 40, later);

        Assert.Equal(5, review.Rating);
        Assert.Equal(40, review.HoursPlayed);
        Assert.Equal(FixedTimeProvider.Default.UtcDateTime, review.CreatedAt);
        Assert.Equal(later.GetUtcNow().UtcDateTime, review.UpdatedAt);
    }

    [Fact]
    public void Validate_AcumulaTodosOsErrosDeEntrada()
    {
        var error = new ReviewRequest(9, new string('x', GameReview.CommentMaxLength + 1), null, -1).Validate();

        Assert.NotNull(error);
        Assert.Equal(["comment", "hoursPlayed", "rating"], error.ValidationErrors!.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Summarize_CalculaMediaEPreencheNotasSemAvaliacao()
    {
        var summary = ReviewService.Summarize(GameId, new Dictionary<int, long> { [5] = 3, [4] = 1 });

        Assert.Equal(4, summary.TotalReviews);
        Assert.Equal(4.75, summary.AverageRating);
        Assert.Equal([1, 2, 3, 4, 5], summary.Distribution.Keys.Order());
        Assert.Equal(0, summary.Distribution[1]);
    }

    [Fact]
    public void Summarize_SemAvaliacoes_MediaZero()
    {
        var summary = ReviewService.Summarize(GameId, new Dictionary<int, long>());

        Assert.Equal(0, summary.TotalReviews);
        Assert.Equal(0, summary.AverageRating);
    }
}
