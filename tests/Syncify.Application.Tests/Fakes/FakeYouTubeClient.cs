using Syncify.Application.YouTube;
using Syncify.Domain.Playlists;

namespace Syncify.Application.Tests.Fakes;

internal sealed class FakeYouTubeClient(YouTubePlaylistResult result) : IYouTubeClient
{
    private int reads;

    /// <summary>What every read returns; a test can change it between runs.</summary>
    public YouTubePlaylistResult Result { get; set; } = result;

    private (TaskCompletionSource Reached, TaskCompletionSource Release)? hold;

    public int Reads => Volatile.Read(ref reads);

    /// <summary>When set, every read throws it, as a bug or a broken network would.</summary>
    public Exception? Throws { get; set; }

    /// <summary>
    /// Holds every later read open until the returned release is called, and signals when one has arrived, so a test
    /// can act while a read is in flight.
    /// </summary>
    public (Task Reached, Action Release) HoldReads()
    {
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hold = (reached, release);
        return (reached.Task, () => release.TrySetResult());
    }

    public async Task<YouTubePlaylistResult> GetPlaylistAsync(YouTubePlaylistId playlistId, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref reads);
        if (hold is var (reached, release))
        {
            reached.TrySetResult();
            await release.Task.WaitAsync(cancellationToken);
        }

        if (Throws is { } exception)
        {
            throw exception;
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
