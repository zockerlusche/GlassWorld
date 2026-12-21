using GlassWorld.Presentation.Ui;

namespace GlassWorld.Presentation.Tests;

/// <summary>
/// A1426 (B10 R5/S6): the licence window's list comes from docs/licenses/index.json (licenses/ next to the game in
/// the package); every text it names is readable, and a missing folder or file is no crash.
/// </summary>
public sealed class LicenseIndexTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "gw-licenses-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void TheRepositoryIndexListsTheShippedComponentsAndEveryTextIsReadable()
    {
        var folder = LicenseIndex.Folder(Path.Combine(TestPaths.Root, "content"));
        Assert.NotNull(folder);
        Assert.Equal(Path.Combine(TestPaths.Root, "docs", "licenses"), folder);

        var entries = LicenseIndex.Load(folder);
        Assert.Contains(entries, e => e.Id == "glassworld" && e.License == "MIT");
        foreach (var id in new[] { "godot", "dotnet", "microsoft-data-sqlite", "sqlitepclraw", "sqlite", "atkinson-hyperlegible", "cc0-sounds", "openssl" })
        {
            Assert.Contains(entries, e => e.Id == id);
        }

        // In the order of the window: the game, its content, then the AI service.
        var parts = entries.Select(e => LicenseIndex.Parts.ToList().IndexOf(e.Part)).ToList();
        Assert.DoesNotContain(-1, parts);
        Assert.Equal(parts.Order(), parts);

        foreach (var entry in entries)
        {
            Assert.NotEmpty(entry.Files);
            foreach (var file in entry.Files)
            {
                Assert.False(string.IsNullOrWhiteSpace(file.Source), $"{entry.Id}: {file.Path} names no source");
                Assert.False(string.IsNullOrWhiteSpace(LicenseIndex.ReadText(folder!, file)), $"{entry.Id}: {file.Path} is not readable");
            }
        }

        // The Apache licence asks for its text to ship: SQLitePCLRaw's is the full text.
        var apache = LicenseIndex.ReadText(folder!, entries.Single(e => e.Id == "sqlitepclraw").Files[0]);
        Assert.Contains("Apache License", apache, StringComparison.Ordinal);
    }

    [Fact]
    public void InThePackageTheFolderBesideTheGameIsTaken()
    {
        var content = Directory.CreateDirectory(Path.Combine(_directory, "content")).FullName;
        Assert.Null(LicenseIndex.Folder(content));
        Assert.Empty(LicenseIndex.Load(null));

        var licenses = Directory.CreateDirectory(Path.Combine(_directory, "licenses")).FullName;
        File.WriteAllText(Path.Combine(licenses, LicenseIndex.IndexFile), """{"entries":[{"id":"a","name":"A","version":"1","license":"MIT","part":"game","files":[{"path":"a/LICENSE","source":"x"}]}]}""");
        Assert.Equal(licenses, LicenseIndex.Folder(content));
        var entry = Assert.Single(LicenseIndex.Load(licenses));
        Assert.Null(LicenseIndex.ReadText(licenses, entry.Files[0])); // missing file: the window says so in words
    }

    [Fact]
    public void ABrokenIndexOrAPathOutsideTheFolderReadsNothing()
    {
        var licenses = Directory.CreateDirectory(Path.Combine(_directory, "licenses")).FullName;
        File.WriteAllText(Path.Combine(licenses, LicenseIndex.IndexFile), "{ not json");
        Assert.Empty(LicenseIndex.Load(licenses));

        File.WriteAllText(Path.Combine(_directory, "secret.txt"), "outside");
        Assert.Null(LicenseIndex.ReadText(licenses, new LicenseFile("../secret.txt", "x")));
    }

    [Fact]
    public void EveryPartHasItsWordsInBothLanguages()
    {
        foreach (var locale in new[] { "de", "en" })
        {
            var text = File.ReadAllText(Path.Combine(TestPaths.Root, "content", "i18n", locale + ".json"));
            Assert.All(LicenseIndex.Parts, part => Assert.Contains($"\"{LicenseIndex.PartKey(part)}\"", text, StringComparison.Ordinal));
        }
    }
}
