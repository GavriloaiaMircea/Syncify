namespace Syncify.Application.Spotify.Login;

public enum SpotifyLoginOutcome
{
    Connected,

    /// <summary>The user declined on Spotify's consent page.</summary>
    Denied,

    /// <summary>
    /// The callback's state is missing, unknown, expired or was already used: the login was not started by this app
    /// in the last ten minutes, or the callback was replayed.
    /// </summary>
    InvalidState,

    /// <summary>Spotify redirected back with an error other than a denial, or with neither code nor error.</summary>
    AuthorizationFailed,

    /// <summary>Spotify refused to exchange the code, e.g. because it expired or was already used.</summary>
    CodeRejected,

    /// <summary>Spotify rate limited the profile request.</summary>
    RateLimited,
}
