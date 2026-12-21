using System.Text.Json;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

public class AddressKeysTests
{
    /// <summary>
    /// A3176 (B2572 R11.3, GWTL #53465/#53534): a stranger's feature nickname has a form per sex for the German article ("die
    /// Hinkende" / "der Hinkende"). The core keeps only the feature id; the decider builds the words from these keys. They are
    /// no address of the game (no plain key, no pronoun), so they are listed here, each with both forms.
    /// </summary>
    private static readonly string[] NicknameKeys =
        [.. new[] { "limping", "tall", "child", "elder", "top_red", "top_orange", "top_brown", "top_green", "top_blue", "top_dark", "top_light" }.Select(f => "msg.nickname." + f)];

    [Theory]
    [InlineData("female", "ui.card.musing.female")]
    [InlineData("male", "ui.card.musing.male")]
    [InlineData(null, "ui.card.musing")]
    [InlineData("", "ui.card.musing")]
    [InlineData("other", "ui.card.musing")]
    public void ATextThatSpeaksOfAnInhabitantHasAFormPerSexAndThePlainOneOtherwise(string? sex, string expected)
    {
        Assert.Equal(expected, AddressKeys.For("ui.card.musing", sex));
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void EverySexedKeyHasBothFormsAndItsPlainTextInTheCatalogue(string language)
    {
        // The forms are built from the plain key, so the check of used keys does not see them (D747 A4).
        var texts = Texts(language);
        foreach (var key in AddressKeys.Sexed)
        {
            Assert.Contains(key, texts.Keys);
            Assert.Contains(key + ".female", texts.Keys);
            Assert.Contains(key + ".male", texts.Keys);
        }
    }

    [Fact]
    public void GermanSpeaksOfAWomanAsSheAndOfAManAsHe()
    {
        var texts = Texts("de");
        foreach (var key in AddressKeys.Sexed)
        {
            var female = " " + texts[key + ".female"].ToLowerInvariant() + " ";
            var male = " " + texts[key + ".male"].ToLowerInvariant() + " ";
            Assert.True(female.Contains(" sie ", StringComparison.Ordinal) || female.Contains(" ihr ", StringComparison.Ordinal), $"{key}.female: {female}");
            Assert.True(male.Contains(" er ", StringComparison.Ordinal) || male.Contains(" ihn ", StringComparison.Ordinal) || male.Contains(" ihm ", StringComparison.Ordinal), $"{key}.male: {male}");
            Assert.DoesNotContain(" er ", female, StringComparison.Ordinal);
            Assert.DoesNotContain(" ihn ", female, StringComparison.Ordinal);
            Assert.DoesNotContain(" ihm ", female, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NoOtherTextOfTheCatalogueHasASexedFormWithoutBeingListed()
    {
        // A form added to the catalogue without its entry in the list would never be shown.
        var listed = AddressKeys.Sexed.Concat(NicknameKeys).SelectMany(k => new[] { k + ".female", k + ".male" }).ToHashSet(StringComparer.Ordinal);
        foreach (var key in Texts("de").Keys.Where(k => k.EndsWith(".female", StringComparison.Ordinal) || k.EndsWith(".male", StringComparison.Ordinal)))
        {
            Assert.Contains(key, listed);
        }
    }

    [Theory]
    [InlineData("de")]
    [InlineData("en")]
    public void EveryListedNicknameHasBothForms(string language)
    {
        var texts = Texts(language);
        Assert.All(NicknameKeys, key => Assert.True(texts.ContainsKey(key + ".female") && texts.ContainsKey(key + ".male"), key));
    }

    private static Dictionary<string, string> Texts(string language)
    {
        using var catalogue = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "i18n", language + ".json")));
        return catalogue.RootElement.GetProperty("entries").EnumerateArray()
            .ToDictionary(e => e.GetProperty("key").GetString()!, e => e.GetProperty("text").GetString()!, StringComparer.Ordinal);
    }
}
