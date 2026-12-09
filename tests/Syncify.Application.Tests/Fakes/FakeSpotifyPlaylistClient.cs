using Syncify.Application.Spotify.Playlists;

namespace Syncify.Application.Tests.Fakes;

/// <summary>Keeps playlists in memory, like Spotify would, and fails the requests a test asks it to.</summary>
internal sealed class FakeSpotifyPlaylistClient : ISpotifyPlaylistClient
{
    private int creates;

    /// <summary>The track URIs of each playlist, by playlist ID, in order.</summary>
    public Dictionary<string, List<string>> Playlists { get; } = new(StringComparer.Ordinal);

    public List<(string Name, string? Description)> Created { get; } = [];

    /// <summary>Every add request, in order, even ones that failed.</summary>
    public List<IReadOnlyList<string>> AddRequests { get; } = [];

    public SpotifyPlaylistResult<SpotifyCreatedPlaylist>? CreateFailure { get; set; }

    public SpotifyPlaylistResult<IReadOnlyList<string>>? ReadFailure { get; set; }

    /// <summary>Answers the add request with this (zero-based) number with the failure instead of adding.</summary>
    public (int Request, SpotifyPlaylistResult<string> Failure)? AddFailure { get; set; }

    /// <summary>When set, a create waits for it before answering.</summary>
    public TaskCompletionSource? CreateGate { get; set; }

    public int Creates => Volatile.Read(ref creates);

    public async Task<SpotifyPlaylistResult<SpotifyCreatedPlaylist>> CreatePlaylistAsync(
        string name,
        string? description,
        CancellationToken cancellationToken)
    {
        var number = Interlocked.Increment(ref creates);
        if (CreateGate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        if (CreateFailure is { } failure)
        {
            return failure;
        }

        lock (Created)
        {
            Created.Add((name, description));
        }

        var id = $"spotifyPlaylist{number}";
        Playlists[id] = [];
        return SpotifyPlaylistResult<SpotifyCreatedPlaylist>.Success(
            new SpotifyCreatedPlaylist(id, new Uri($"https://open.spotify.com/playlist/{id}")));
    }

    public Task<SpotifyPlaylistResult<string>> AddTracksAsync(
        string playlistId,
        IReadOnlyList<string> trackUris,
        CancellationToken cancellationToken)
    {
        trackUris.Count.ShouldBeInRange(1, SpotifyTrackUri.MaxPerAddRequest);
        var request = AddRequests.Count;
        AddRequests.Add(trackUris);

        if (AddFailure is { } failure && failure.Request == request)
        {
            return Task.FromResult(failure.Failure);
        }

        if (!Playlists.TryGetValue(playlistId, out var playlist))
        {
            return Task.FromResult(SpotifyPlaylistResult<string>.Failure(SpotifyPlaylistError.NotFound));
        }

        playlist.AddRange(trackUris);
        return Task.FromResult(SpotifyPlaylistResult<string>.Success($"snapshot{request}"));
    }

    public Task<SpotifyPlaylistResult<IReadOnlyList<string>>> GetTrackUrisAsync(string playlistId, CancellationToken cancellationToken)
    {
        if (ReadFailure is { } failure)
        {
            return Task.FromResult(failure);
        }

        return Task.FromResult(Playlists.TryGetValue(playlistId, out var playlist)
            ? SpotifyPlaylistResult<IReadOnlyList<string>>.Success([.. playlist])
            : SpotifyPlaylistResult<IReadOnlyList<string>>.Failure(SpotifyPlaylistError.NotFound));
    }
}
