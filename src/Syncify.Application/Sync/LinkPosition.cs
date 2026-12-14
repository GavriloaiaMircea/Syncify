namespace Syncify.Application.Sync;

/// <summary>Where a link's run found a video: the link and the video's position in the YouTube playlist.</summary>
public sealed record LinkPosition(Guid LinkId, int Position);
