namespace Syncify.Application.Spotify.Login;

/// <summary>
/// The connected user's access token, kept in memory only, and the lock that lets one caller at a time refresh it.
/// A singleton shared by every request: the token lasts about an hour, and after a restart it is gone until the stored
/// refresh token gets a new one. It holds no scoped service; the refresh is handed in by the scoped caller for the
/// length of one call (see <see cref="SpotifyUserTokenService"/>).
/// </summary>
public sealed class SpotifyUserAccessToken(TimeProvider timeProvider) : IDisposable
{
    /// <summary>A token is refreshed this long before it expires, so it never expires on its way to Spotify.</summary>
    public static readonly TimeSpan RefreshMargin = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim refreshLock = new(1, 1);
    private volatile CachedToken? current;

    /// <summary>The token and its expiry, or null when there is none (no login or refresh since the app started, or disconnected).</summary>
    public (string Value, DateTimeOffset ExpiresAt)? Current => current is { } token ? (token.Value, token.ExpiresAt) : null;

    public void Set(string accessToken, DateTimeOffset expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
        current = new CachedToken(accessToken, expiresAt);
    }

    public void Clear() => current = null;

    /// <summary>
    /// Drops a token Spotify rejected before its expiry. Only that token: another request may already have replaced it
    /// with a fresh one.
    /// </summary>
    public void Invalidate(string rejectedToken)
    {
        if (current is { } token && token.Value == rejectedToken)
        {
            Interlocked.CompareExchange(ref current, null, token);
        }
    }

    /// <summary>
    /// The cached token while it is valid; otherwise runs <paramref name="refresh"/>, one caller at a time. Callers that
    /// waited for another caller's refresh get the token it stored instead of refreshing again.
    /// </summary>
    public async Task<SpotifyAccessTokenResult> GetOrRefreshAsync(
        Func<CancellationToken, Task<SpotifyAccessTokenResult>> refresh,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(refresh);

        if (ValidToken() is { } token)
        {
            return SpotifyAccessTokenResult.Success(token);
        }

        await refreshLock.WaitAsync(cancellationToken);
        try
        {
            return ValidToken() is { } renewed
                ? SpotifyAccessTokenResult.Success(renewed)
                : await refresh(cancellationToken);
        }
        finally
        {
            refreshLock.Release();
        }
    }

    public void Dispose() => refreshLock.Dispose();

    private string? ValidToken() =>
        current is { } token && timeProvider.GetUtcNow() < token.ExpiresAt - RefreshMargin ? token.Value : null;

    private sealed record CachedToken(string Value, DateTimeOffset ExpiresAt);
}
