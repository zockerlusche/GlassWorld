using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlassWorld.Presentation.Ui;

/// <summary>One licence file of a component: its path under the licence folder and where it comes from.</summary>
/// <param name="Path">Path relative to the licence folder, with forward slashes.</param>
/// <param name="Source">Where the text was taken from (URL or NuGet package and version).</param>
public sealed record LicenseFile(
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("source")] string Source);

/// <summary>A shipped component with its licence (one entry of <c>docs/licenses/index.json</c>).</summary>
/// <param name="Id">Stable id.</param>
/// <param name="Name">Name as the component calls itself (not translated).</param>
/// <param name="Version">Version shipped.</param>
/// <param name="License">Licence name (SPDX id where there is one).</param>
/// <param name="Part">Where it ships: <c>game</c>, <c>content</c> or <c>ai_service</c>.</param>
/// <param name="Files">The licence texts, unchanged from their source.</param>
public sealed record LicenseEntry(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("license")] string License,
    [property: JsonPropertyName("part")] string Part,
    [property: JsonPropertyName("files")] IReadOnlyList<LicenseFile> Files);

/// <summary>
/// The licence texts that ship with the game (A1426, B10 R5/S6): read from <c>licenses/index.json</c> next to the
/// game, or in the repository from <c>docs/licenses/index.json</c>. <c>tools/licenses/check_licenses.py</c> keeps
/// the index complete against LICENSES.md; the licence window shows it. Never throws for a missing or broken file:
/// the window then says so calmly.
/// </summary>
public static class LicenseIndex
{
    /// <summary>The file name of the index inside the licence folder.</summary>
    public const string IndexFile = "index.json";

    /// <summary>The order of the parts in the window: the game, its content, then the AI service.</summary>
    public static readonly IReadOnlyList<string> Parts = ["game", "content", "ai_service"];

    /// <summary>The translation key that names a part (ui.licenses.part.&lt;part&gt;).</summary>
    public static string PartKey(string part) => "ui.licenses.part." + part;

    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = false };

    /// <summary>
    /// The licence folder for a content folder: <c>licenses/</c> beside it in the package, <c>docs/licenses/</c>
    /// beside it in the repository; null when neither holds an index.
    /// </summary>
    /// <param name="contentDirectory">The real content folder (<c>ContentLocator.RealContentDirectory</c>).</param>
    public static string? Folder(string contentDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(contentDirectory);
        var parent = Directory.GetParent(Path.GetFullPath(contentDirectory))?.FullName;
        if (parent is null)
        {
            return null;
        }

        foreach (var candidate in new[] { Path.Combine(parent, "licenses"), Path.Combine(parent, "docs", "licenses") })
        {
            if (File.Exists(Path.Combine(candidate, IndexFile)))
            {
                return candidate;
            }
        }

        return null;
    }

    /// <summary>The entries of the index, ordered by part (see <see cref="Parts"/>) and then by name; empty when the index cannot be read.</summary>
    /// <param name="folder">The licence folder.</param>
    public static IReadOnlyList<LicenseEntry> Load(string? folder)
    {
        if (folder is null || !File.Exists(Path.Combine(folder, IndexFile)))
        {
            return [];
        }

        try
        {
            var index = JsonSerializer.Deserialize<IndexDocument>(File.ReadAllText(Path.Combine(folder, IndexFile)), Json);
            return [.. (index?.Entries ?? [])
                .Where(e => e is not null && !string.IsNullOrWhiteSpace(e.Name) && e.Files is not null)
                .OrderBy(e => Rank(e.Part))
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The text of a licence file, unchanged; null when it is missing, unreadable or lies outside the folder.</summary>
    /// <param name="folder">The licence folder.</param>
    /// <param name="file">The file of an entry.</param>
    public static string? ReadText(string folder, LicenseFile file)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentNullException.ThrowIfNull(file);
        var root = Path.GetFullPath(folder);
        var path = Path.GetFullPath(Path.Combine(root, file.Path));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int Rank(string part)
    {
        var index = Parts.ToList().IndexOf(part);
        return index < 0 ? Parts.Count : index;
    }

    private sealed record IndexDocument([property: JsonPropertyName("entries")] IReadOnlyList<LicenseEntry>? Entries);
}
