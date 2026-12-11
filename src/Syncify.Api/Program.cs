using System.Text.Json.Serialization;
using Scalar.AspNetCore;
using Syncify.Api;
using Syncify.Api.Endpoints;
using Syncify.Application;
using Syncify.Infrastructure;
using Syncify.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

var webOrigins = builder.Configuration.GetSection("Cors:WebOrigins").Get<string[]>() ?? [];

builder.Services.AddCors(options =>
{
    options.AddPolicy("Web", policy =>
        policy.WithOrigins(webOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod());
});
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOptions<WebOptions>()
    .BindConfiguration(WebOptions.SectionName)
    .ValidateDataAnnotations();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.AddApplication();
builder.Services.AddInfrastructure();

var app = builder.Build();

await app.Services.MigrateDatabaseAsync(app.Lifetime.ApplicationStopping);

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

// Also under "Testing", the Api tests' environment, which loads neither appsettings.Development.json nor user secrets.
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.MapDevEndpoints();
}

app.UseCors("Web");

app.MapSpotifyAuthEndpoints();
app.MapPlaylistEndpoints();
app.MapReviewEndpoints();

app.MapGet("/health", (TimeProvider timeProvider) => Results.Ok(new
{
    status = "ok",
    service = "syncify-api",
    timestamp = timeProvider.GetUtcNow()
}));

await app.RunAsync();
