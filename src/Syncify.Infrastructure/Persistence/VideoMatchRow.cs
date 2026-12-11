using Syncify.Domain.Sync;

namespace Syncify.Infrastructure.Persistence;

internal sealed class VideoMatchRow
{
    public required string YouTubeVideoId { get; set; }

    public VideoMatchStatus Status { get; set; }

    public string? SpotifyTrackId { get; set; }

    public DateTimeOffset MatchedAt { get; set; }

    public bool ResolvedByOwner { get; set; }
}
