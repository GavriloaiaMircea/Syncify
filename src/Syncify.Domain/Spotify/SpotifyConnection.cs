namespace Syncify.Domain.Spotify;

/// <summary>
/// The owner's connected Spotify account. There is only ever one.
/// </summary>
public sealed class SpotifyConnection
{
    // Spotify documents refresh tokens as valid for "6 months (180 days)" after the user authorizes; refreshing does not
    // extend them. A fixed 180 days, not calendar months, so the app never assumes a token lives longer than it does.
    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(180);

    private SpotifyConnection(
        string accountId,
        string? displayName,
        string refreshToken,
        IReadOnlyList<string> scopes,
        DateTimeOffset authorizedAt)
    {
        AccountId = accountId;
        DisplayName = displayName;
        RefreshToken = refreshToken;
        Scopes = scopes;
        AuthorizedAt = authorizedAt;
    }

    /// <summary>The Spotify <c>account_id</c> from <c>GET /me</c>.</summary>
    public string AccountId { get; }

    /// <summary>Spotify allows accounts without a display name.</summary>
    public string? DisplayName { get; }

    public string RefreshToken { get; private set; }

    /// <summary>Granted scopes, distinct and sorted.</summary>
    public IReadOnlyList<string> Scopes { get; }

    /// <summary>When the user logged in. Token rotation does not change it.</summary>
    public DateTimeOffset AuthorizedAt { get; }

    public DateTimeOffset RefreshTokenExpiresAt => AuthorizedAt + RefreshTokenLifetime;

    /// <summary>A new connection, made when the user has just logged in.</summary>
    public static SpotifyConnection Authorize(
        string accountId,
        string? displayName,
        string refreshToken,
        IEnumerable<string> scopes,
        TimeProvider timeProvider) =>
        Restore(accountId, displayName, refreshToken, scopes, timeProvider.GetUtcNow());

    /// <summary>A connection read back from storage.</summary>
    public static SpotifyConnection Restore(
        string accountId,
        string? displayName,
        string refreshToken,
        IEnumerable<string> scopes,
        DateTimeOffset authorizedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        ArgumentNullException.ThrowIfNull(scopes);

        var normalizedScopes = scopes
            .Select(scope => scope.Trim())
            .Where(scope => scope.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();

        return new SpotifyConnection(
            accountId,
            string.IsNullOrWhiteSpace(displayName) ? null : displayName,
            refreshToken,
            normalizedScopes,
            authorizedAt.ToUniversalTime());
    }

    /// <summary>
    /// Stores the refresh token that a token refresh returned in place of the old one. The expiry date stays the same.
    /// </summary>
    public void ReplaceRefreshToken(string refreshToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
        RefreshToken = refreshToken;
    }

    public bool HasScope(string scope) => Scopes.Contains(scope, StringComparer.Ordinal);

    public bool IsRefreshTokenExpired(TimeProvider timeProvider) => timeProvider.GetUtcNow() >= RefreshTokenExpiresAt;

    /// <summary>True when the user should log in again soon, before the refresh token stops working.</summary>
    public bool IsRefreshTokenExpiringWithin(TimeSpan window, TimeProvider timeProvider) =>
        timeProvider.GetUtcNow() + window >= RefreshTokenExpiresAt;
}
