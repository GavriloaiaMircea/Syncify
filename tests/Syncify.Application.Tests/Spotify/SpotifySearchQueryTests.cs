using Syncify.Application.Spotify;
using Syncify.Domain.Matching;

namespace Syncify.Application.Tests.Spotify;

public sealed class SpotifySearchQueryTests
{
    [Fact]
    public void For_KnownArtist_ReturnsStrictThenFreeTextQuery()
    {
        SpotifySearchQuery.For(Track("Bilionera", "Otilia"))
            .ShouldBe(["track:bilionera artist:otilia", "otilia bilionera"]);
    }

    [Fact]
    public void For_DiacriticsAndCapitals_AreNormalized()
    {
        SpotifySearchQuery.For(Track("Dacă dragostea era pe BANI", "Leo de la Izvoare"))
            .ShouldBe(["track:daca dragostea era pe bani artist:leo de la izvoare", "leo de la izvoare daca dragostea era pe bani"]);
    }

    [Fact]
    public void For_VersionInBrackets_IsOnlyInFreeTextQuery()
    {
        // Spotify writes versions as "Strig La Cer - Live", so the strict query must not require the brackets.
        SpotifySearchQuery.For(Track("Strig la cer (Live)", "Adrian Minune"))
            .ShouldBe(["track:strig la cer artist:adrian minune", "adrian minune strig la cer live"]);
    }

    [Fact]
    public void For_SeveralArtists_FiltersOnTheFirst()
    {
        SpotifySearchQuery.For(Track("Mai Stai", "ASU", "Vali Vijelie", "Boby"))
            .ShouldBe(["track:mai stai artist:asu", "asu mai stai"]);
    }

    [Fact]
    public void For_UnknownArtist_SearchesTheWholeTitleOnce()
    {
        // The title may still name the artist ("Theo Rose x Valentin Dinu Pacatul Meu"), which free text finds.
        SpotifySearchQuery.For(Track("Theo Rose x Valentin Dinu Pacatul Meu"))
            .ShouldBe(["theo rose x valentin dinu pacatul meu"]);
    }

    [Theory]
    [InlineData("Senorita (\"Beau, beau ...\")", "Dl. Problema")]
    [InlineData("Remix: partea a doua", "Artist: X")]
    public void For_QuotesAndColonsInTitle_CannotBecomeQuerySyntax(string title, string artist)
    {
        var queries = SpotifySearchQuery.For(Track(title, artist));

        queries.ShouldAllBe(query => !query.Contains('"'));
        queries[0].Count(c => c == ':').ShouldBe(2);
        queries[1].ShouldNotContain(':');
    }

    [Fact]
    public void For_TitleIsOnlyABracket_UsesItRatherThanAnEmptyFilter()
    {
        SpotifySearchQuery.For(Track("(Intro)", "Delia"))
            .ShouldBe(["track:intro artist:delia", "delia intro"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("❤️🔥")]
    public void For_NothingSearchable_ReturnsNoQueries(string title)
    {
        SpotifySearchQuery.For(Track(title, "Delia")).ShouldBeEmpty();
    }

    [Fact]
    public void For_BlankArtist_IsTreatedAsUnknown()
    {
        SpotifySearchQuery.For(Track("Bilionera", " ")).ShouldBe(["bilionera"]);
    }

    [Theory]
    [InlineData(300, "Otilia")]
    [InlineData(300, "")]
    [InlineData(240, "Leo de la Izvoare")]
    [InlineData(251, "ASU")]
    [InlineData(1000, "Adrian Minune")]
    public void For_LongTitle_EveryQueryFitsAndEndsOnAWholeWord(int titleLength, string artist)
    {
        var title = Words(titleLength);
        var titleWords = title.Split(' ').ToHashSet();
        var normalizedArtist = TextNormalizer.Normalize(artist);

        var queries = SpotifySearchQuery.For(Track(title, artist));

        queries.ShouldNotBeEmpty();
        queries.ShouldAllBe(query => query.Length <= SpotifySearchQuery.MaxLength);
        foreach (var query in queries)
        {
            var songPart = query.Replace("track:", "").Replace($" artist:{normalizedArtist}", "");
            if (normalizedArtist.Length > 0 && songPart.StartsWith(normalizedArtist + " ", StringComparison.Ordinal))
            {
                songPart = songPart[(normalizedArtist.Length + 1)..];
            }

            songPart.Split(' ').ShouldAllBe(word => titleWords.Contains(word));
        }
    }

    [Fact]
    public void For_LongTitle_KeepsTheArtistFilterWhole()
    {
        var queries = SpotifySearchQuery.For(Track(Words(300), "Leo de la Izvoare"));

        queries[0].ShouldStartWith("track:");
        queries[0].ShouldEndWith(" artist:leo de la izvoare");
        queries[1].ShouldStartWith("leo de la izvoare ");
    }

    [Fact]
    public void For_ArtistLeavesNoRoomForTheSong_DropsTheStrictQuery()
    {
        var artist = Words(SpotifySearchQuery.MaxLength - "track:".Length - " artist:".Length);

        var queries = SpotifySearchQuery.For(Track("Bilionera", artist));

        queries.ShouldHaveSingleItem().Length.ShouldBeLessThanOrEqualTo(SpotifySearchQuery.MaxLength);
        queries[0].ShouldNotContain(':');
    }

    [Fact]
    public void For_QueryOfExactlyMaxLength_IsKeptWhole()
    {
        var title = new string('a', 100) + " " + new string('b', SpotifySearchQuery.MaxLength - 101);

        SpotifySearchQuery.For(Track(title)).ShouldBe([title]);
    }

    [Fact]
    public void For_SingleWordLongerThanMaxLength_IsCutAtTheLimit()
    {
        var title = new string('a', SpotifySearchQuery.MaxLength + 10);

        SpotifySearchQuery.For(Track(title)).ShouldBe([new string('a', SpotifySearchQuery.MaxLength)]);
    }

    private static TrackInfo Track(string title, params string[] artists) => new(title, artists);

    /// <summary>Normalized words of varying length ("cuvant0 cu1 cuvantul2 ...") at least <paramref name="length"/> characters long.</summary>
    private static string Words(int length)
    {
        string[] stems = ["cuvant", "cu", "cuvantul", "c"];
        var words = new List<string>();
        for (var i = 0; string.Join(' ', words).Length < length; i++)
        {
            words.Add($"{stems[i % stems.Length]}{i}");
        }

        return string.Join(' ', words);
    }
}
