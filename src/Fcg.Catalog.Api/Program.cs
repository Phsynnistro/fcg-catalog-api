using Fcg.Catalog.Api.Application;
using Fcg.Catalog.Api.Infrastructure;
using Fcg.Catalog.Api.Infrastructure.Observability;
using Fcg.Catalog.Api.Infrastructure.Persistence;
using Fcg.Catalog.Api.Presentation;
using Fcg.Catalog.Api.Presentation.Endpoints;

var builder = WebApplication.CreateBuilder(args);

builder.Services
    .AddApiDefaults()
    .AddApplication()
    .AddInfrastructure(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapApiDocs("FCG • Catalog API");
app.MapHealthEndpoints();
app.MapMetricsEndpoint();     // Fase 3: GET /metrics (formato Prometheus), raspado pelo Prometheus
app.MapGameEndpoints();
app.MapOrderEndpoints();
app.MapLibraryEndpoints();
app.MapReviewEndpoints();     // Fase 3: avaliações (MongoDB + Redis)

await app.Services.InitializeDatabaseAsync<CatalogDbContext>(app.Lifetime.ApplicationStopping);
await app.RunAsync();
