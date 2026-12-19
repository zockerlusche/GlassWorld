using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A3104 (A1392 PR2, GWTL #51534): the resting body and the grave are catalog types with no properties at all - nothing in the
/// world may eat, carry, burn, build with or fill them; the core protects them through life/death.json. Both have a gentle look
/// and a name in both languages.
/// </summary>
public sealed class RestingBodyAndGraveTests
{
    private static readonly string Content = Path.Combine(TestData.Root, "content");

    private static T Read<T>(params string[] path)
        where T : class => ContractSerializer.Deserialize<T>(File.ReadAllText(Path.Combine([Content, .. path])));

    [Theory]
    [InlineData("departed")]
    [InlineData("grave")]
    public void TheTypeHasNoPropertiesALookAndANameInBothLanguages(string id)
    {
        var type = Assert.Single(Read<ObjectTypes>("objects", "start-catalog.json").Types, t => t.Id == id);
        Assert.Empty(type.Properties);

        Assert.Contains(Read<LookObjects>("look", "objects.json").Visuals, v => v.Types.Contains(id));
        foreach (var language in new[] { "de", "en" })
        {
            var text = File.ReadAllText(Path.Combine(Content, "i18n", language + ".json"));
            Assert.Contains($"\"key\": \"vocab.object.{id}\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void TheShippedDeathRuleLaysTheseTypes()
    {
        // A3104 part 2: life/death.json names the departed person and the grave of the start catalog.
        var death = Read<LifeDeath>("life", "death.json");
        Assert.Equal(("departed", "grave"), (death.BodyType, death.GraveType));
    }
}
