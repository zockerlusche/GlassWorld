using GlassWorld.Simulation.Time;

namespace GlassWorld.Simulation.Tests;

/// <summary>Access to the repository's content files for tests.</summary>
internal static class TestData
{
    /// <summary>
    /// B2937 (A3096): the two of a start pair no longer know each other at the start. A test that needs two who have found
    /// each other (company, togetherness, warmth) makes them so: this relationship and met both ways.
    /// </summary>
    public static readonly Objects.Relation FoundEachOther = new(0.6, 0.7, 0.5);

    /// <summary>B2937 (A3096): makes two inhabitants a pair that has found each other (met both ways, <see cref="FoundEachOther"/>).</summary>
    public static void Acquaint(Inhabitants.Inhabitant a, Inhabitants.Inhabitant b)
    {
        a.Met.Add(b.Id);
        b.Met.Add(a.Id);
        a.Relationships.Set(b.Id, FoundEachOther);
        b.Relationships.Set(a.Id, FoundEachOther);
    }

    /// <summary>B2937 (A3096): the members of each start group have found each other (for tests built on familiar pairs).</summary>
    public static void AcquaintStartPairs(IEnumerable<Inhabitants.Inhabitant> all)
    {
        var list = all.ToList();
        foreach (var a in list)
        {
            foreach (var b in list.Where(b => b != a && b.Group == a.Group && string.CompareOrdinal(a.Id, b.Id) < 0))
            {
                Acquaint(a, b);
            }
        }
    }

    private static readonly Lazy<string> RootPath = new(() =>
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "GlassWorld.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Repository root not found.");
    });

    public static string Root => RootPath.Value;

    private static readonly Lazy<string> WithoutLight = new(() =>
    {
        var source = Path.Combine(Root, "content");
        var target = Path.Combine(Path.GetTempPath(), "glassworld-content-without-light-" + Path.GetRandomFileName());
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            if (relative.StartsWith("light" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            var to = Path.Combine(target, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                Directory.Delete(target, recursive: true);
            }
            catch (IOException)
            {
            }
        };
        return target;
    });

    /// <summary>
    /// A1689: the game's content without the light data (content/light) - for tests of another mechanic (weather, exploration,
    /// requests) whose worlds start at midnight and must see as by day; how the light joins in is LightAndSightTests'. One
    /// copy per test run, removed when it ends.
    /// </summary>
    public static string ContentWithoutLight => WithoutLight.Value;

    /// <summary>Calendar from the real content/world/time.json (validated against its schema).</summary>
    public static WorldCalendar Calendar() =>
        WorldCalendar.FromJson(File.ReadAllText(Path.Combine(Root, "content", "world", "time.json")));
}
