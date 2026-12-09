using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Tests.Spotify.Login;

public sealed class PendingSpotifyLoginsTests
{
    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero));

    [Fact]
    public void TryTake_KnownState_ReturnsItsVerifier()
    {
        var logins = new PendingSpotifyLogins(time);
        logins.Add("state-1", "verifier-1");
        logins.Add("state-2", "verifier-2");

        logins.TryTake("state-2", out var verifier).ShouldBeTrue();

        verifier.ShouldBe("verifier-2");
    }

    [Fact]
    public void TryTake_SameStateTwice_SucceedsOnlyOnce()
    {
        var logins = new PendingSpotifyLogins(time);
        logins.Add("state", "verifier");
        logins.TryTake("state", out _).ShouldBeTrue();

        logins.TryTake("state", out var verifier).ShouldBeFalse();

        verifier.ShouldBeNull();
    }

    [Theory]
    [InlineData("other-state")]
    [InlineData("STATE")]
    [InlineData("")]
    [InlineData(null)]
    public void TryTake_UnknownState_ReturnsFalse(string? state)
    {
        var logins = new PendingSpotifyLogins(time);
        logins.Add("state", "verifier");

        logins.TryTake(state, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData(9 * 60 + 59, true)]
    [InlineData(10 * 60, false)]
    [InlineData(60 * 60, false)]
    public void TryTake_AfterSomeTime_ExpiresAfterTenMinutes(int secondsLater, bool expected)
    {
        var logins = new PendingSpotifyLogins(time);
        logins.Add("state", "verifier");

        time.Advance(TimeSpan.FromSeconds(secondsLater));

        logins.TryTake("state", out _).ShouldBe(expected);
    }
}
