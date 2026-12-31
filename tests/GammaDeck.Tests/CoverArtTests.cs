using System;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace GammaDeck.Tests;

public sealed class CoverArtTests
{
    [Theory]
    [InlineData("Hunt Showdown", "Hunt Showdown|Hunt")]
    [InlineData("Tarkov Indoor", "Tarkov")]
    [InlineData("Desktop", "")]
    [InlineData("Profile 5", "")]
    [InlineData("Gece - Tarkov (2)", "Tarkov 2|Tarkov")]
    public void Queries_DropWordsThatAreNotTheGame(string name, string expected) =>
        Assert.Equal(expected, string.Join('|', CoverArt.Queries(name)));

    [Theory]
    [InlineData("EscapeFromTarkov.exe", "Escape From Tarkov")]
    [InlineData("cs2.exe", "cs2")]
    [InlineData("r5apex_dx12.exe", "r5apex dx12")]
    public void SplitWords_ReadsExeNames(string exe, string expected) => Assert.Equal(expected, CoverArt.SplitWords(exe));

    [Fact]
    public void PickResult_NeedsEveryWord()
    {
        const string json = """{"items":[{"id":1,"name":"Hunting Simulator"},{"id":594650,"name":"Hunt: Showdown 1896"}]}""";
        Assert.Equal(594650, CoverArt.PickResult(json, "Hunt Showdown"));
        Assert.Equal(0, CoverArt.PickResult(json, "Tarkov"));
        Assert.Equal(0, CoverArt.PickResult("""{"total":0}""", "Hunt"));
    }

    [Fact]
    public void HeroUrl_PrefersTheLargestAndStaysOnSteam()
    {
        static string Json(string format, string assets) =>
            """{"response":{"store_items":[{"assets":{"asset_url_format":""" + $"\"{format}\",{assets}" + "}}]}}";
        const string both = "\"library_hero\":\"a/library_hero.jpg\",\"library_hero_2x\":\"a/library_hero_2x.jpg\"";

        Assert.Equal("https://shared.akamai.steamstatic.com/store_item_assets/steam/apps/1/a/library_hero_2x.jpg?t=5",
            CoverArt.HeroUrl(Json("steam/apps/1/${FILENAME}?t=5", both))!.AbsoluteUri);
        Assert.EndsWith("library_hero.jpg", CoverArt.HeroUrl(Json("steam/apps/1/${FILENAME}", "\"library_hero\":\"library_hero.jpg\""))!.AbsoluteUri);
        Assert.Equal("shared.akamai.steamstatic.com", CoverArt.HeroUrl(Json("//evil.example.com/${FILENAME}", both))!.Host);
        Assert.Null(CoverArt.HeroUrl(Json("x/${FILENAME}", "\"header\":\"h.jpg\"")));
        Assert.Null(CoverArt.HeroUrl("{}"));
    }

    [Fact]
    public void FindFocus_FindsTheDetailedPart()
    {
        const int w = 384, h = 124;
        var px = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 230; x < 270; x++) px[y * w + x] = (byte)((x / 4 + y / 4) % 2 * 255);
        double focus = CoverArt.FindFocus(BitmapSource.Create(w, h, 96, 96, PixelFormats.Gray8, null, px, w));
        Assert.InRange(focus, 0.6, 0.7);
    }
}
