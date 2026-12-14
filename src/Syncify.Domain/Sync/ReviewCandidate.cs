namespace Syncify.Domain.Sync;

/// <summary>
/// The Spotify track the matcher was not sure about, kept only while the owner has not decided (Spotify Developer
/// Terms): exactly what the review screen shows, nothing more.
/// </summary>
public sealed record ReviewCandidate
{
    public ReviewCandidate(string spotifyTrackId, string trackName, IReadOnlyList<string> artists, TimeSpan duration)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spotifyTrackId);
        ArgumentNullException.ThrowIfNull(trackName);
        ArgumentNullException.ThrowIfNull(artists);

        SpotifyTrackId = spotifyTrackId;
        TrackName = trackName;
        Artists = [.. artists];
        Duration = duration;
    }

    public string SpotifyTrackId { get; }

    public string TrackName { get; }

    public IReadOnlyList<string> Artists { get; }

    public TimeSpan Duration { get; }

    public Uri SpotifyTrackUrl => new($"https://open.spotify.com/track/{SpotifyTrackId}");

    // Compares the artists by value, so a candidate read back from storage equals the one stored.
    public bool Equals(ReviewCandidate? other) =>
        other is not null
        && SpotifyTrackId == other.SpotifyTrackId
        && TrackName == other.TrackName
        && Artists.SequenceEqual(other.Artists)
        && Duration == other.Duration;

    public override int GetHashCode() => HashCode.Combine(SpotifyTrackId, TrackName, Artists.Count, Duration);
}
