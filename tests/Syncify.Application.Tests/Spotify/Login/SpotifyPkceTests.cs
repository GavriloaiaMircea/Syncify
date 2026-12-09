using System.Text.RegularExpressions;
using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Tests.Spotify.Login;

public sealed partial class SpotifyPkceTests
{
    [Fact]
    public void ChallengeFor_KnownVerifier_IsUnpaddedBase64UrlOfSha256()
    {
        // Computed independently: printf <verifier> | openssl dgst -sha256 -binary | base64, gave
        // "N9P6yRIYV6gONvfp3M8/LObP1edXNeDot+7IZMwT2QE=", here made URL-safe and unpadded.
        SpotifyPkce.ChallengeFor("dBjftJeZ4CVP-mJ92K1D8YNGBPcUzwndbaJeDfkiCs8")
            .ShouldBe("N9P6yRIYV6gONvfp3M8_LObP1edXNeDot-7IZMwT2QE");
    }

    [Fact]
    public void CreateCodeVerifier_Always_IsWithinTheRfcLengthAndAlphabet()
    {
        var verifier = SpotifyPkce.CreateCodeVerifier();

        verifier.Length.ShouldBeInRange(43, 128);
        UnreservedCharacters().IsMatch(verifier).ShouldBeTrue();
    }

    [Fact]
    public void CreateCodeVerifier_TwoCalls_AreDifferent()
    {
        SpotifyPkce.CreateCodeVerifier().ShouldNotBe(SpotifyPkce.CreateCodeVerifier());
    }

    [Fact]
    public void CreateState_TwoCalls_AreDifferentAndUrlSafe()
    {
        var first = SpotifyPkce.CreateState();
        var second = SpotifyPkce.CreateState();

        first.ShouldNotBe(second);
        first.Length.ShouldBeGreaterThanOrEqualTo(43);
        UnreservedCharacters().IsMatch(first).ShouldBeTrue();
    }

    // RFC 7636 section 4.1: ALPHA / DIGIT / "-" / "." / "_" / "~".
    [GeneratedRegex("^[A-Za-z0-9._~-]+$")]
    private static partial Regex UnreservedCharacters();
}
