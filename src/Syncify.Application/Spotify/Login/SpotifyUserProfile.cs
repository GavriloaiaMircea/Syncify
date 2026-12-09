namespace Syncify.Application.Spotify.Login;

/// <param name="AccountId">Spotify's <c>account_id</c>, which it asks apps to use for account linking.</param>
/// <param name="DisplayName">Null when the account has none.</param>
public sealed record SpotifyUserProfile(string AccountId, string? DisplayName);
