using Microsoft.Extensions.Time.Testing;
using Syncify.Domain.Spotify;

namespace Syncify.Domain.Tests.Spotify;

public sealed class SpotifyConnectionTests
{
    private static readonly DateTimeOffset LoginTime = new(2026, 12, 8, 20, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(LoginTime);

    [Fact]
    public void Authorize_ValidInput_StoresEveryFieldAndLoginTime()
    {
        var connection = SpotifyConnection.Authorize(
            "account-1", "Mircea", "refresh-1", ["playlist-modify-private", "user-read-private"], time);

        connection.AccountId.ShouldBe("account-1");
        connection.DisplayName.ShouldBe("Mircea");
        connection.RefreshToken.ShouldBe("refresh-1");
        connection.Scopes.ShouldBe(["playlist-modify-private", "user-read-private"]);
        connection.AuthorizedAt.ShouldBe(LoginTime);
    }

    [Fact]
    public void Authorize_MessyScopes_AreTrimmedDistinctAndSorted()
    {
        var connection = SpotifyConnection.Authorize(
            "account-1", null, "refresh-1", [" user-read-private", "playlist-modify-private", "", "user-read-private"], time);

        connection.Scopes.ShouldBe(["playlist-modify-private", "user-read-private"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Authorize_NoDisplayName_StoresNull(string? displayName)
    {
        var connection = SpotifyConnection.Authorize("account-1", displayName, "refresh-1", [], time);

        connection.DisplayName.ShouldBeNull();
    }

    [Theory]
    [InlineData("", "refresh-1")]
    [InlineData(" ", "refresh-1")]
    [InlineData("account-1", "")]
    [InlineData("account-1", " ")]
    public void Authorize_MissingAccountIdOrToken_Throws(string accountId, string refreshToken) =>
        Should.Throw<ArgumentException>(() => SpotifyConnection.Authorize(accountId, null, refreshToken, [], time));

    [Fact]
    public void Restore_NonUtcTime_IsStoredAsUtc()
    {
        var local = new DateTimeOffset(2026, 12, 8, 22, 0, 0, TimeSpan.FromHours(2));

        var connection = SpotifyConnection.Restore("account-1", null, "refresh-1", [], local);

        connection.AuthorizedAt.Offset.ShouldBe(TimeSpan.Zero);
        connection.AuthorizedAt.ShouldBe(LoginTime);
    }

    [Fact]
    public void ReplaceRefreshToken_Rotation_KeepsAuthorizedAtAndExpiry()
    {
        var connection = SpotifyConnection.Authorize("account-1", null, "refresh-1", [], time);
        time.Advance(TimeSpan.FromDays(30));

        connection.ReplaceRefreshToken("refresh-2");

        connection.RefreshToken.ShouldBe("refresh-2");
        connection.AuthorizedAt.ShouldBe(LoginTime);
        connection.RefreshTokenExpiresAt.ShouldBe(LoginTime.AddMonths(6));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ReplaceRefreshToken_Blank_ThrowsAndKeepsOldToken(string refreshToken)
    {
        var connection = SpotifyConnection.Authorize("account-1", null, "refresh-1", [], time);

        Should.Throw<ArgumentException>(() => connection.ReplaceRefreshToken(refreshToken));
        connection.RefreshToken.ShouldBe("refresh-1");
    }

    [Fact]
    public void RefreshTokenExpiresAt_IsSixMonthsAfterLogin()
    {
        var connection = SpotifyConnection.Authorize("account-1", null, "refresh-1", [], time);

        connection.RefreshTokenExpiresAt.ShouldBe(new DateTimeOffset(2027, 6, 8, 20, 0, 0, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(1, true)]
    public void IsRefreshTokenExpired_AroundExpiry_IsTrueFromExpiryOn(int secondsAfterExpiry, bool expected)
    {
        var connection = SpotifyConnection.Authorize("account-1", null, "refresh-1", [], time);
        time.SetUtcNow(connection.RefreshTokenExpiresAt.AddSeconds(secondsAfterExpiry));

        connection.IsRefreshTokenExpired(time).ShouldBe(expected);
    }

    [Theory]
    [InlineData(20, false)]
    [InlineData(14, true)]
    [InlineData(0, true)]
    public void IsRefreshTokenExpiringWithin_TwoWeekWindow_IsTrueInsideIt(int daysLeft, bool expected)
    {
        var connection = SpotifyConnection.Authorize("account-1", null, "refresh-1", [], time);
        time.SetUtcNow(connection.RefreshTokenExpiresAt.AddDays(-daysLeft));

        connection.IsRefreshTokenExpiringWithin(TimeSpan.FromDays(14), time).ShouldBe(expected);
    }

    [Theory]
    [InlineData("playlist-modify-private", true)]
    [InlineData("PLAYLIST-MODIFY-PRIVATE", false)]
    [InlineData("playlist-read-private", false)]
    public void HasScope_ExactScopeName_IsTrueOnlyWhenGranted(string scope, bool expected)
    {
        var connection = SpotifyConnection.Authorize("account-1", null, "refresh-1", ["playlist-modify-private"], time);

        connection.HasScope(scope).ShouldBe(expected);
    }
}
