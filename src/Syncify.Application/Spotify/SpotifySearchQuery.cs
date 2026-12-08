using Syncify.Domain.Matching;

namespace Syncify.Application.Spotify;

/// <summary>Builds the Spotify search queries for a track, most precise first.</summary>
public static class SpotifySearchQuery
{
    /// <summary>The longest <c>q</c> Spotify accepts.</summary>
    public const int MaxLength = 250;

    /// <summary>
    /// With a known artist: a field-filtered query on the bare song name, then free text that keeps version words
    /// such as "remix" or "live". Without one, the whole title as free text, since it may still contain the artist.
    /// Terms are normalized, so quotes and colons in titles cannot be read as query syntax. Queries longer than
    /// <see cref="MaxLength"/> lose words from the end of the song.
    /// </summary>
    public static IReadOnlyList<string> For(TrackInfo track)
    {
        var song = TextNormalizer.Normalize(track.Title);
        var coreSong = TitleNoise.CoreTitle(track.Title) is { Length: > 0 } core ? core : song;
        var artist = track.Artists.Select(TextNormalizer.Normalize).FirstOrDefault(name => name.Length > 0);

        if (song.Length == 0)
        {
            return [];
        }

        if (artist is null)
        {
            return [Shorten(song, MaxLength)];
        }

        var queries = new List<string>(2);

        // The artist filter is kept whole; with no room left for the song the strict query is dropped.
        var artistFilter = $" artist:{artist}";
        var strictSong = Shorten(coreSong, MaxLength - "track:".Length - artistFilter.Length);
        if (strictSong.Length > 0)
        {
            queries.Add($"track:{strictSong}{artistFilter}");
        }

        // Free text has no filter to protect: the song comes last, so it is shortened first.
        queries.Add(Shorten($"{artist} {song}", MaxLength));
        return queries;
    }

    /// <summary>Cuts normalized text to at most <paramref name="maxLength"/> characters at a space between words.</summary>
    private static string Shorten(string text, int maxLength)
    {
        if (text.Length <= maxLength)
        {
            return text;
        }

        if (maxLength <= 0)
        {
            return "";
        }

        var lastSpace = text.LastIndexOf(' ', maxLength);
        // A single word longer than the limit has no boundary to cut at.
        return lastSpace > 0 ? text[..lastSpace] : text[..maxLength];
    }
}
