using Syncify.Domain.Sync;

namespace Syncify.Domain.Tests.Sync;

/// <summary>Review snapshots with made-up Spotify names and IDs.</summary>
internal static class Reviews
{
    public static ReviewSnapshot Snapshot(string trackId = "fakeTrack0000000000001") =>
        new("Fake Artist - Fake Song (Videoclip Oficial)", "Fake Label", new ReviewCandidate(trackId, "Fake Song", ["Fake Artist"], TimeSpan.FromSeconds(181)));
}
