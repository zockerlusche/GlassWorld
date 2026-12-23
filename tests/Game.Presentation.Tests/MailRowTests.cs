using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

public sealed class MailRowTests
{
    [Fact]
    public void ABuildersKnockNamesPropertiesAndANeedKnockDoesNot()
    {
        // A1602: a stuck builder's detail is properties (comma-separated) - each becomes its property word; a knock
        // about a need keeps its need detail and has no property words.
        var builder = new MailRow("m-000001", "inh-1", 1, "knock", "msg.mail.build_missing", "building_material,burnable", 0) { AboutBuilding = true };
        Assert.Equal(["vocab.property.building_material", "vocab.property.burnable"], builder.PropertyKeys);
        var need = new MailRow("m-000002", "inh-1", 1, "knock", "msg.mail.knock", "hunger", 0);
        Assert.Empty(need.PropertyKeys);
    }

    [Fact]
    public void ABuildersKnockWithoutBeliefsSaysItIsNotSureAndOtherMessagesKeepTheirText()
    {
        // A3208 (GWTL #55052): the knock names what the builder believes; believing nothing, the text says it is not sure
        // instead of an empty list.
        var unsure = new MailRow("m-000001", "inh-1", 1, "knock", "msg.mail.build_stuck", string.Empty, 0) { AboutBuilding = true };
        Assert.Equal("msg.mail.build_stuck_unsure", unsure.ShownTextKey);
        var none = new MailRow("m-000002", "inh-1", 1, "knock", "msg.mail.build_missing", null, 0) { AboutBuilding = true };
        Assert.Equal("msg.mail.build_missing_unsure", none.ShownTextKey);
        var sure = new MailRow("m-000003", "inh-1", 1, "knock", "msg.mail.build_stuck", "burnable", 0) { AboutBuilding = true };
        Assert.Equal("msg.mail.build_stuck", sure.ShownTextKey);
        var need = new MailRow("m-000004", "inh-1", 1, "knock", "msg.mail.knock", null, 0);
        Assert.Equal("msg.mail.knock", need.ShownTextKey);

        // Both unsure texts exist in German and English.
        foreach (var language in new[] { "de", "en" })
        {
            var text = File.ReadAllText(Path.Combine(TestPaths.Root, "content", "i18n", language + ".json"));
            Assert.Contains("\"msg.mail.build_stuck_unsure\"", text, StringComparison.Ordinal);
            Assert.Contains("\"msg.mail.build_missing_unsure\"", text, StringComparison.Ordinal);
        }
    }
}
