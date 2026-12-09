using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Syncify.Api.Tests.Spotify;

namespace Syncify.Api.Tests;

/// <summary>
/// The real app, with its real services, against a test database and a fake Spotify. Runs as "Testing" so neither
/// appsettings.Development.json nor the owner's user secrets are loaded.
/// </summary>
internal sealed class SyncifyApiFactory(string connectionString, string spotifyUrl) : WebApplicationFactory<Program>
{
    public const string WebBaseUrl = "http://dashboard.test";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Syncify", connectionString);
        builder.UseSetting("Web:BaseUrl", WebBaseUrl);
        builder.UseSetting("Spotify:ClientId", SpotifyFake.ClientId);
        builder.UseSetting("Spotify:ClientSecret", "test-client-secret");
        builder.UseSetting("Spotify:AccountsBaseAddress", spotifyUrl + "/accounts/");
        builder.UseSetting("Spotify:ApiBaseAddress", spotifyUrl + "/v1/");
        builder.UseSetting("Spotify:MaxRequestsPerSecond", "1000");
    }

    public HttpClient CreateBrowser() => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
}
