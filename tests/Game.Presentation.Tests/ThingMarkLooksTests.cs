using System.Text.Json;
using GlassWorld.Contracts;
using GlassWorld.Contracts.Validation;
using GlassWorld.Presentation.World;

namespace GlassWorld.Presentation.Tests;

/// <summary>A1394 part 6b (B9 R28, A3161): a carved or painted thing shows its mark.</summary>
public sealed class ThingMarkLooksTests
{
    private static LookObjects Looks() =>
        ContractSerializer.Deserialize<LookObjects>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "objects.json")));

    [Fact]
    public void EachMarkIsDrawnOncePerThingAndAnUnknownMarkNot()
    {
        var drawn = ThingMarkLooks.Drawn([("obj-2", "painted"), ("obj-1", "carved"), ("obj-1", "carved"), ("obj-3", "unknown")], Looks().Marks);
        Assert.Equal(["obj-1|carved", "obj-2|painted"], drawn.Select(d => d.Key));
        Assert.Empty(ThingMarkLooks.Drawn([("obj-1", "carved")], null));
    }

    [Fact]
    public void EveryMarkTheWorldCanLeaveHasALookInPaletteColours()
    {
        var looks = Looks();
        using var effects = JsonDocument.Parse(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "effects", "basic-actions.json")));
        var left = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rule in effects.RootElement.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Array).SelectMany(p => p.Value.EnumerateArray()))
        {
            if (rule.ValueKind == JsonValueKind.Object && rule.TryGetProperty("marks", out var mark) && mark.GetString() is { } id)
            {
                left.Add(id);
            }
        }

        Assert.NotEmpty(left);
        var palette = ContractSerializer.Deserialize<LookPalette>(File.ReadAllText(Path.Combine(TestPaths.Root, "content", "look", "palette.json")));
        var colours = palette.Colors.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        Assert.All(left, id => Assert.Contains(looks.Marks!, l => l.Mark == id));
        Assert.All(looks.Marks!, l => Assert.Contains(l.Color, colours));
    }
}
