using Microsoft.Extensions.Time.Testing;
using Syncify.Application.Spotify.Login;

namespace Syncify.Application.Tests.Spotify.Login;

public sealed class SpotifyUserAccessTokenTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider time = new(Now);
    private readonly SpotifyUserAccessToken holder;

    public SpotifyUserAccessTokenTests() => holder = new SpotifyUserAccessToken(time);

    public void Dispose() => holder.Dispose();

    [Fact]
    public void Clear_AfterSet_ForgetsTheToken()
    {
        holder.Set("token", Now.AddHours(1));
        holder.Current.ShouldBe(("token", Now.AddHours(1)));

        holder.Clear();

        holder.Current.ShouldBeNull();
    }

    [Fact]
    public void Invalidate_CurrentToken_ForgetsIt()
    {
        holder.Set("rejected", Now.AddHours(1));

        holder.Invalidate("rejected");

        holder.Current.ShouldBeNull();
    }

    [Fact]
    public void Invalidate_TokenAlreadyReplaced_KeepsTheNewOne()
    {
        holder.Set("fresh", Now.AddHours(1));

        holder.Invalidate("rejected");

        holder.Current.ShouldBe(("fresh", Now.AddHours(1)));
    }

    [Theory]
    [InlineData(120, false)]
    [InlineData(61, false)]
    [InlineData(60, true)]
    [InlineData(0, true)]
    [InlineData(-10, true)]
    public async Task GetOrRefreshAsync_SecondsBeforeExpiry_RefreshesWithinTheLastMinute(int secondsLeft, bool refreshes)
    {
        holder.Set("cached", Now.AddSeconds(secondsLeft));
        var refreshed = false;

        var result = await holder.GetOrRefreshAsync(_ =>
        {
            refreshed = true;
            return Task.FromResult(SpotifyAccessTokenResult.Success("new"));
        }, CancellationToken.None);

        refreshed.ShouldBe(refreshes);
        result.AccessToken.ShouldBe(refreshes ? "new" : "cached");
    }

    [Fact]
    public void ToString_SuccessfulResult_DoesNotContainTheToken()
    {
        SpotifyAccessTokenResult.Success("secret-token").ToString().ShouldNotContain("secret-token");
    }
}
