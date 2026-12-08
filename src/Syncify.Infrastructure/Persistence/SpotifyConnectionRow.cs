namespace Syncify.Infrastructure.Persistence;

/// <summary>
/// How a <see cref="Domain.Spotify.SpotifyConnection"/> is stored. A separate type so that the refresh token only ever
/// reaches the database encrypted.
/// </summary>
internal sealed class SpotifyConnectionRow
{
    // The table holds at most one row: a fixed key with a check constraint makes a second one impossible.
    public const short SingletonId = 1;

    public short Id { get; set; } = SingletonId;

    public required string AccountId { get; set; }

    public string? DisplayName { get; set; }

    public required string ProtectedRefreshToken { get; set; }

    public required string[] Scopes { get; set; }

    public DateTimeOffset AuthorizedAt { get; set; }
}
