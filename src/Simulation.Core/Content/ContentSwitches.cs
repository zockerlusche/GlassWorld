using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlassWorld.Simulation.Content;

/// <summary>
/// A2843 (D3723 B10): sets data values of the loaded content for one world - the switches a scenario run sets with
/// <c>--set KEY=VALUE</c> and a world keeps in its specification. Only keys of <c>content/headless/switches.json</c>
/// can be set. A key is a path: the content part first (<c>body</c> for <see cref="ContentSet.Body"/>), then the JSON
/// names below it (<c>stores</c>, <c>enabled</c>). The value is read as the value's type (true/false, a number in
/// invariant culture, a text). Nothing here decides an outcome: it only lets a run use other data. The content passed in
/// is never changed (review GWTL #50594): one loaded content serves several worlds - the tests' shared content, the
/// game's content for a loaded world with switches and the next new world without.
/// </summary>
public static class ContentSwitches
{
    /// <summary>The data file of the allowed switches, under the content folder.</summary>
    public const string DataFile = "headless/switches.json";

    private static readonly MethodInfo ShallowCopy = typeof(object).GetMethod(nameof(MemberwiseClone), BindingFlags.NonPublic | BindingFlags.Instance)!;

    /// <summary>
    /// The content with the switches set, as a copy: the content set itself shallow, every part a switch touches (the
    /// first name of its key) deep, so <paramref name="content"/> stays as it was. Without switches the content itself.
    /// Throws on a key that is not allowed or a value that does not fit.
    /// </summary>
    public static ContentSet With(ContentSet content, IReadOnlyDictionary<string, string> switches)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(switches);
        if (switches.Count == 0)
        {
            return content;
        }

        var copy = (ContentSet)ShallowCopy.Invoke(content, null)!;
        foreach (var part in switches.Keys.Select(k => k.Split('.')[0]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (typeof(ContentSet).GetProperty(Pascal(part), BindingFlags.Public | BindingFlags.Instance) is { } property
                && property.GetValue(content) is { } value)
            {
                property.SetValue(copy, JsonSerializer.Deserialize(JsonSerializer.Serialize(value, value.GetType()), value.GetType()));
            }
        }

        Apply(copy, switches);
        return copy;
    }

    /// <summary>Sets every switch on <paramref name="content"/> in place (only ever on a copy, see <see cref="With"/>).</summary>
    private static void Apply(ContentSet content, IReadOnlyDictionary<string, string> switches)
    {
        foreach (var (key, value) in switches.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            if (content.Switches?.Switches.Any(s => s.Key == key) != true)
            {
                throw new ArgumentException($"'{key}' is no data switch (allowed: {string.Join(", ", Allowed(content))}).", nameof(switches));
            }

            var (owner, property) = Resolve(content, key);
            property.SetValue(owner, Parse(key, value, property.PropertyType));
        }
    }

    /// <summary>The keys that can be set, in the order of the data.</summary>
    public static IReadOnlyList<string> Allowed(ContentSet content) =>
        [.. (content ?? throw new ArgumentNullException(nameof(content))).Switches?.Switches.Select(s => s.Key) ?? []];

    /// <summary>Problems of the data: a listed key that names no settable value of the content (checked at load).</summary>
    public static IEnumerable<string> Problems(ContentSet content)
    {
        ArgumentNullException.ThrowIfNull(content);
        foreach (var key in Allowed(content))
        {
            string? problem = null;
            try
            {
                Resolve(content, key);
            }
            catch (ArgumentException error)
            {
                problem = error.Message;
            }

            if (problem is not null)
            {
                yield return problem;
            }
        }
    }

    private static (object Owner, PropertyInfo Property) Resolve(ContentSet content, string key)
    {
        var parts = key.Split('.');
        object? owner = content;
        PropertyInfo? property = typeof(ContentSet).GetProperty(Pascal(parts[0]), BindingFlags.Public | BindingFlags.Instance);
        for (var i = 1; i < parts.Length; i++)
        {
            owner = property?.GetValue(owner);
            if (owner is null)
            {
                throw new ArgumentException($"'{key}': '{parts[i - 1]}' is not in the loaded content.", nameof(key));
            }

            property = owner.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(p => p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name == parts[i]);
        }

        if (property is null || owner is null || !property.CanWrite || property.SetMethod?.IsPublic != true)
        {
            throw new ArgumentException($"'{key}' names no value that can be set.", nameof(key));
        }

        return (owner, property);
    }

    private static object? Parse(string key, string value, Type type)
    {
        var target = Nullable.GetUnderlyingType(type) ?? type;
        object? parsed = target switch
        {
            _ when target == typeof(bool) => bool.TryParse(value, out var b) ? b : null,
            _ when target == typeof(int) => int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : null,
            _ when target == typeof(long) => long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : null,
            _ when target == typeof(double) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null,
            _ when target == typeof(string) => value,
            _ => null,
        };
        return parsed ?? throw new ArgumentException($"'{key}': '{value}' is no {target.Name}.", nameof(value));
    }

    private static string Pascal(string snake) =>
        string.Concat(snake.Split('_').Where(w => w.Length > 0).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
}
