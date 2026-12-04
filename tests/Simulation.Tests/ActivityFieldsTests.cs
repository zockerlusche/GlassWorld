using GlassWorld.Contracts;
using GlassWorld.Simulation.Content;

namespace GlassWorld.Simulation.Tests;

/// <summary>
/// A1653 (D1017 §3, B2707, TH171): every action and every process belongs to exactly one activity field, as data; the
/// fields come from the processes and rules, there is no list of professions in the code.
/// </summary>
public sealed class ActivityFieldsTests
{
    private static readonly Lazy<ContentSet> Content = new(() => ContentSet.Load(Path.Combine(TestData.Root, "content")));

    private static HashSet<string> Ids(VocabularyKind kind) =>
        Content.Value.Vocabularies[kind].Entries.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void EveryActionAndEveryProcessOfTheDataHasExactlyOneField()
    {
        var map = Content.Value.ActivityFields;
        Assert.NotNull(map);
        var actions = map.Fields.SelectMany(f => f.Actions).ToList();
        var processes = map.Fields.SelectMany(f => f.Processes).ToList();
        Assert.Equal(Ids(VocabularyKind.Action).Order(StringComparer.Ordinal), actions.Order(StringComparer.Ordinal));
        Assert.Equal(Ids(VocabularyKind.Process).Order(StringComparer.Ordinal), processes.Order(StringComparer.Ordinal));
        Assert.Equal(Ids(VocabularyKind.Activity_field).Order(StringComparer.Ordinal), map.Fields.Select(f => f.Field).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void NoProfessionGrowsOutOfEverydayLifeOrTogethernessAllOtherFieldsCan()
    {
        // B2978: every inhabitant leads in these two every day - no profession 'sleeping' or 'talking'. Absent = true.
        var map = Content.Value.ActivityFields!;
        var noCalling = map.Fields.Where(f => f.Calling == false).Select(f => f.Field).Order(StringComparer.Ordinal);
        Assert.Equal(["everyday", "togetherness"], noCalling);
        Assert.All(map.Fields.Where(f => f.Field is not ("everyday" or "togetherness")), f => Assert.NotEqual(false, f.Calling));
    }

    [Fact]
    public void AMapThatDoesNotFitTheVocabulariesIsRefusedAndSaysWhy()
    {
        HashSet<string> fields = ["fire", "gathering"];
        HashSet<string> actions = ["pick_up", "add_fuel", "eat"];
        HashSet<string> processes = ["heat"];
        HashSet<string> skills = ["gathering"];
        ActivityField Field(string id, string[] a, string[] p, string? skill = null) => new() { Field = id, Actions = a, Processes = p, Skill = skill };

        var good = new ActivityFields { Fields = [Field("fire", ["add_fuel", "eat"], ["heat"]), Field("gathering", ["pick_up"], [], "gathering")] };
        ContentSet.CheckActivityFields(good, fields, actions, processes, skills);

        string Refused(ActivityFields map) =>
            Assert.Throws<InvalidDataException>(() => ContentSet.CheckActivityFields(map, fields, actions, processes, skills)).Message;

        Assert.Contains("action 'eat' has no field", Refused(new() { Fields = [Field("fire", ["add_fuel"], ["heat"]), Field("gathering", ["pick_up"], [])] }), StringComparison.Ordinal);
        Assert.Contains("action 'pick_up' in more than one field", Refused(new() { Fields = [Field("fire", ["add_fuel", "eat", "pick_up"], ["heat"]), Field("gathering", ["pick_up"], [])] }), StringComparison.Ordinal);
        Assert.Contains("process 'heat' has no field", Refused(new() { Fields = [Field("fire", ["add_fuel", "eat"], []), Field("gathering", ["pick_up"], [])] }), StringComparison.Ordinal);
        Assert.Contains("unknown field 'cooking'", Refused(new() { Fields = [Field("cooking", ["add_fuel", "eat"], ["heat"]), Field("gathering", ["pick_up"], [])] }), StringComparison.Ordinal);
        Assert.Contains("unknown skill 'smithing'", Refused(new() { Fields = [Field("fire", ["add_fuel", "eat"], ["heat"], "smithing"), Field("gathering", ["pick_up"], [])] }), StringComparison.Ordinal);
    }
}
