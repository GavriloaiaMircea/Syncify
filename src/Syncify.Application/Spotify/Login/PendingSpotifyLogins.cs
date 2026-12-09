using System.Diagnostics.CodeAnalysis;

namespace Syncify.Application.Spotify.Login;

/// <summary>
/// Logins that were started and wait for Spotify's callback, keyed by <c>state</c>. In memory: a login that is
/// interrupted by a restart is simply started again. Each state can be taken once, and only within
/// <see cref="Lifetime"/>.
/// </summary>
public sealed class PendingSpotifyLogins(TimeProvider timeProvider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private readonly Lock sync = new();
    private readonly Dictionary<string, PendingLogin> pending = new(StringComparer.Ordinal);

    public void Add(string state, string codeVerifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(state);
        ArgumentException.ThrowIfNullOrWhiteSpace(codeVerifier);

        lock (sync)
        {
            var now = timeProvider.GetUtcNow();

            // Logins that were never finished would otherwise pile up for as long as the app runs.
            foreach (var expired in pending.Where(entry => IsExpired(entry.Value, now)).Select(entry => entry.Key).ToList())
            {
                pending.Remove(expired);
            }

            pending[state] = new PendingLogin(codeVerifier, now + Lifetime);
        }
    }

    /// <summary>
    /// Removes the login with this state and returns its code verifier. False when the state is unknown, was already
    /// taken, or has expired.
    /// </summary>
    public bool TryTake(string? state, [NotNullWhen(true)] out string? codeVerifier)
    {
        codeVerifier = null;
        if (string.IsNullOrEmpty(state))
        {
            return false;
        }

        lock (sync)
        {
            if (!pending.Remove(state, out var login) || IsExpired(login, timeProvider.GetUtcNow()))
            {
                return false;
            }

            codeVerifier = login.CodeVerifier;
            return true;
        }
    }

    private static bool IsExpired(PendingLogin login, DateTimeOffset now) => now >= login.ExpiresAt;

    private sealed record PendingLogin(string CodeVerifier, DateTimeOffset ExpiresAt);
}
