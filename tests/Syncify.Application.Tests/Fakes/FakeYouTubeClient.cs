using Syncify.Application.YouTube;
using Syncify.Domain.Playlists;

namespace Syncify.Application.Tests.Fakes;

internal sealed class FakeYouTubeClient(YouTubePlaylistResult result) : IYouTubeClient
{
    private int reads;

    /// <summary>What every read returns; a test can change it between runs.</summary>
    public YouTubePlaylistResult Result { get; set; } = result;

    /// <summary>When set, a read waits for it (or for its cancellation token) before answering.</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Signalled when a read has started, so a test can act while it waits on <see cref="Gate"/>.</summary>
    public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Reads => Volatile.Read(ref reads);

    public async Task<YouTubePlaylistResult> GetPlaylistAsync(YouTubePlaylistId playlistId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref reads);
        ReadStarted.TrySetResult();
        if (Gate is { } gate)
        {
            await gate.Task.WaitAsync(cancellationToken);
        }

        return Result;
    }

    public static YouTubePlaylistId PlaylistId { get; } =
        YouTubePlaylistId.TryParse("PLOp8kZQdZGQs", out var id) ? id : throw new InvalidOperationException();

    public static FakeYouTubeClient WithVideos(params YouTubeVideo[] videos) =>
        new(YouTubePlaylistResult.Success(new YouTubePlaylist(PlaylistId, "Test playlist", "Me", videos)));

    public static YouTubeVideo Video(int position, string title, string? channel = "Label", int seconds = 180) =>
        new($"video{position:D7}", title, channel, TimeSpan.FromSeconds(seconds), position, VideoAvailability.Available);

    public static YouTubeVideo DeletedVideo(int position) =>
        new($"video{position:D7}", "Deleted video", null, null, position, VideoAvailability.Unavailable);
}
