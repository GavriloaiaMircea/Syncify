using Syncify.Domain.Sync;

namespace Syncify.Application.Sync;

/// <summary>A link with the state of its sync job.</summary>
public sealed record PlaylistLinkView(PlaylistLink Link, SyncJobState State);
