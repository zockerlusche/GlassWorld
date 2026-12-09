using System.IO.Compression;
using System.Text.Json;
using GlassWorld.Simulation.Decisions;

namespace GlassWorld.Simulation.Data;

/// <summary>
/// A2412 (B2982, report D2860): the decision log is the save's largest growing part - every answer and command, and the
/// fingerprint of every old request (A1750), about 15 KB a game day. The save keeps it in blocks of
/// <see cref="EntriesPerBlock"/> entries, each a JSON array of <c>[kind, request_id, tick, json, note]</c> compressed
/// with Brotli. Lossless: the same entries in the same order come back, so the replay from the seed, the hash and the
/// answers do not change. Saves from before keep their rows in <c>decision_log</c> and still load.
/// </summary>
public static class DecisionLogBlocks
{
    /// <summary>Entries per block (a block is packed and read as a whole).</summary>
    public const int EntriesPerBlock = 512;

    /// <summary>Packs entries into one block.</summary>
    public static byte[] Pack(IReadOnlyList<DecisionLogEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        using var raw = new MemoryStream();
        using (var json = new Utf8JsonWriter(raw))
        {
            json.WriteStartArray();
            foreach (var e in entries)
            {
                json.WriteStartArray();
                json.WriteStringValue(e.Kind.ToString());
                json.WriteStringValue(e.RequestId);
                json.WriteNumberValue(e.Tick);
                json.WriteStringValue(e.Json);
                if (e.Note is { } note)
                {
                    json.WriteStringValue(note);
                }
                else
                {
                    json.WriteNullValue();
                }

                json.WriteEndArray();
            }

            json.WriteEndArray();
        }

        using var packed = new MemoryStream();
        using (var brotli = new BrotliStream(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            raw.Position = 0;
            raw.CopyTo(brotli);
        }

        return packed.ToArray();
    }

    /// <summary>The entries of a block of <see cref="Pack"/>.</summary>
    /// <exception cref="InvalidDataException">The block is not one this codec wrote.</exception>
    public static List<DecisionLogEntry> Unpack(byte[] block)
    {
        ArgumentNullException.ThrowIfNull(block);
        try
        {
            using var brotli = new BrotliStream(new MemoryStream(block), CompressionMode.Decompress);
            using var raw = new MemoryStream();
            brotli.CopyTo(raw);
            using var document = JsonDocument.Parse(raw.ToArray());
            var entries = new List<DecisionLogEntry>(document.RootElement.GetArrayLength());
            foreach (var e in document.RootElement.EnumerateArray())
            {
                entries.Add(new DecisionLogEntry(
                    Enum.Parse<DecisionLogKind>(e[0].GetString()!),
                    e[1].GetString()!,
                    e[2].GetInt64(),
                    e[3].GetString()!,
                    e[4].ValueKind == JsonValueKind.Null ? null : e[4].GetString()));
            }

            return entries;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or IndexOutOfRangeException or IOException)
        {
            throw new InvalidDataException("Decision log block: not readable.", ex);
        }
    }
}
