using System.Diagnostics.CodeAnalysis;

namespace Syncify.Application.Sync;

public sealed record SyncLeaseAttempt(SyncLease? Lease, SyncLeaseRefusal Refusal)
{
    [MemberNotNullWhen(true, nameof(Lease))]
    public bool IsAcquired => Lease is not null;
}

public enum SyncLeaseRefusal
{
    None,

    /// <summary>Another job holds the lease for the same key.</summary>
    AlreadyHeld,

    /// <summary>A disconnect is deleting the sync data.</summary>
    Blocked,
}
