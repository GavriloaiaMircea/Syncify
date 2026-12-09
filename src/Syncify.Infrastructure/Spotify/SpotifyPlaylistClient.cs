using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Options;
using Syncify.Application.Spotify.Login;
using Syncify.Application.Spotify.Playlists;

namespace Syncify.Infrastructure.Spotify;

/// <summary>
/// Playlist calls with the user's token, on the <see cref="SpotifyLoginClient.UserApiHttpClientName"/> client so they
/// share the app-wide <see cref="SpotifyRequestGate"/>. Scoped, like the <see cref="SpotifyUserTokenService"/> it gets
/// tokens from; the token is attached to each request here rather than in a handler, because handlers live in their
/// own DI scope.
/// </summary>
internal sealed class SpotifyPlaylistClient(
    IHttpClientFactory httpClientFactory,
    SpotifyUserTokenService tokens,
    IOptions<SpotifyOptions> options,
    TimeProvider timeProvider) : ISpotifyPlaylistClient
{
    /// <summary>The most URIs Spotify accepts in one add request.</summary>
    public const int MaxUrisPerRequest = SpotifyTrackUri.MaxPerAddRequest;

    /// <summary>Items per page when reading a playlist (Spotify allows up to 100).</summary>
    public const int PageSize = 50;

    // Only what the sync needs: the item URIs, and whether there is another page.
    public const string ItemFields = "next,items(item(uri))";

    private const string TrackUriPrefix = "spotify:track:";

    public async Task<SpotifyPlaylistResult<SpotifyCreatedPlaylist>> CreatePlaylistAsync(
        string name,
        string? description,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        return await SendAsync(
            () => new HttpRequestMessage(HttpMethod.Post, "me/playlists")
            {
                // Private: the owner chose not to publish synced playlists on their profile.
                Content = JsonContent.Create(new CreatePlaylistRequest(name, description, Public: false)),
            },
            async (response, token) =>
            {
                var playlist = await response.Content.ReadFromJsonAsync<CreatedPlaylistResponse>(token)
                    ?? throw new InvalidOperationException("Spotify POST /me/playlists returned an empty body.");
                var url = playlist.ExternalUrls?.Spotify
                    ?? throw new InvalidOperationException("Spotify POST /me/playlists returned no Spotify URL.");
                return new SpotifyCreatedPlaylist(playlist.Id, new Uri(url));
            },
            cancellationToken);
    }

    public async Task<SpotifyPlaylistResult<string>> AddTracksAsync(
        string playlistId,
        IReadOnlyList<string> trackUris,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playlistId);
        ArgumentNullException.ThrowIfNull(trackUris);
        if (trackUris.Count == 0)
        {
            throw new ArgumentException("There must be at least one track to add.", nameof(trackUris));
        }

        SpotifyPlaylistResult<string>? result = null;
        foreach (var batch in trackUris.Chunk(MaxUrisPerRequest))
        {
            // No position: Spotify appends, so batches sent in order keep the order.
            result = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Post, $"playlists/{Uri.EscapeDataString(playlistId)}/items")
                {
                    Content = JsonContent.Create(new AddItemsRequest(batch)),
                },
                async (response, token) =>
                    (await response.Content.ReadFromJsonAsync<SnapshotResponse>(token))?.SnapshotId
                    ?? throw new InvalidOperationException("Spotify POST /playlists/{id}/items returned no snapshot_id."),
                cancellationToken);

            if (!result.IsSuccess)
            {
                return result;
            }
        }

        return result!;
    }

    public async Task<SpotifyPlaylistResult<IReadOnlyList<string>>> GetTrackUrisAsync(
        string playlistId,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playlistId);

        var uris = new List<string>();
        for (var offset = 0; ; offset += PageSize)
        {
            var url = $"playlists/{Uri.EscapeDataString(playlistId)}/items" +
                $"?fields={Uri.EscapeDataString(ItemFields)}&limit={PageSize}&offset={offset}";
            var page = await SendAsync(
                () => new HttpRequestMessage(HttpMethod.Get, url),
                async (response, token) => await response.Content.ReadFromJsonAsync<PlaylistItemsPage>(token)
                    ?? throw new InvalidOperationException("Spotify GET /playlists/{id}/items returned an empty body."),
                cancellationToken);

            if (!page.IsSuccess)
            {
                return page.AsFailure<IReadOnlyList<string>>();
            }

            // item is null for a track Spotify no longer has; local files and episodes have other URI kinds.
            uris.AddRange(page.Value.Items
                .Select(entry => entry.Item?.Uri)
                .OfType<string>()
                .Where(uri => uri.StartsWith(TrackUriPrefix, StringComparison.Ordinal)));

            if (page.Value.Next is null)
            {
                return SpotifyPlaylistResult<IReadOnlyList<string>>.Success(uris);
            }
        }
    }

    private async Task<SpotifyPlaylistResult<T>> SendAsync<T>(
        Func<HttpRequestMessage> createRequest,
        Func<HttpResponseMessage, CancellationToken, Task<T>> readResponse,
        CancellationToken cancellationToken)
        where T : class
    {
        var http = httpClientFactory.CreateClient(SpotifyLoginClient.UserApiHttpClientName);

        for (var attempt = 0; ; attempt++)
        {
            var token = await tokens.GetAccessTokenAsync(cancellationToken);
            if (!token.IsSuccess)
            {
                return SpotifyPlaylistResult<T>.From(token);
            }

            var (sent, retryAfter) = await SpotifyRateLimitRetries.SendAsync(
                http,
                () =>
                {
                    var request = createRequest();
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
                    return request;
                },
                options.Value,
                timeProvider,
                cancellationToken);
            if (sent is null)
            {
                return SpotifyPlaylistResult<T>.RateLimited(retryAfter);
            }

            using var response = sent;
            switch (response.StatusCode)
            {
                // The token was revoked or expired early: refresh once. A fresh token rejected again is not a token problem.
                case HttpStatusCode.Unauthorized when attempt == 0:
                    tokens.Invalidate(token.AccessToken);
                    continue;
                case HttpStatusCode.Forbidden:
                    return SpotifyPlaylistResult<T>.Failure(SpotifyPlaylistError.Forbidden);
                case HttpStatusCode.NotFound:
                    return SpotifyPlaylistResult<T>.Failure(SpotifyPlaylistError.NotFound);
            }

            if (!response.IsSuccessStatusCode)
            {
                var message = (await SpotifyErrorBody.ReadAsync(response, cancellationToken))?.Message;
                throw new HttpRequestException(
                    $"Spotify {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.AbsolutePath} failed with " +
                    $"{(int)response.StatusCode} ({message ?? "no message"}).",
                    inner: null,
                    response.StatusCode);
            }

            return SpotifyPlaylistResult<T>.Success(await readResponse(response, cancellationToken));
        }
    }
}
