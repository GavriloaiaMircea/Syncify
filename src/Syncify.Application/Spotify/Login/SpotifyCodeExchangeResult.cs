using System.Diagnostics.CodeAnalysis;

namespace Syncify.Application.Spotify.Login;

public sealed record SpotifyCodeExchangeResult
{
    private SpotifyCodeExchangeResult(SpotifyUserTokens? tokens, string? error)
    {
        Tokens = tokens;
        Error = error;
    }

    public SpotifyUserTokens? Tokens { get; }

    /// <summary>
    /// Spotify's OAuth error code when it refused the code, e.g. <c>invalid_grant</c> for a code that expired or was
    /// already used.
    /// </summary>
    public string? Error { get; }

    [MemberNotNullWhen(true, nameof(Tokens))]
    [MemberNotNullWhen(false, nameof(Error))]
    public bool IsSuccess => Tokens is not null;

    public static SpotifyCodeExchangeResult Success(SpotifyUserTokens tokens) => new(tokens, null);

    public static SpotifyCodeExchangeResult Rejected(string error) => new(null, error);
}
