using System.Text.Json;
using System.Text.Json.Nodes;

namespace ItemTrackerPlugin.Page;

/// <summary>
/// Keeps <see cref="PageMemoryState"/> in a small file of the tracker's data root, for the page. Item
/// Tracker 1.1's window kept it in the page's own browser storage; inside the OCRX window the page is a
/// sandboxed frame where that storage throws, so the page asks the plugin instead (<c>remember</c>) and
/// gets it back as <c>{ "type": "ocrx:view-memory", "data": ... }</c> on every opening. Losing it costs
/// only a default place and a reset notice shown again, so a file that cannot be read or written is
/// logged by the caller and otherwise ignored.
/// </summary>
internal sealed class PageMemory
{
    internal const string Type = "ocrx:view-memory";
    internal const string FileName = "page-memory.json";

    private readonly string _path;
    private readonly Lock _gate = new();
    private PageMemoryState _current;

    public PageMemory(string path)
    {
        _path = path;
        _current = Read(path);
    }

    public PageMemoryState Current
    {
        get { lock (_gate) return _current; }
    }

    /// <summary>Takes the new state, then writes it; the state is kept for this run even if the write fails.</summary>
    public void Save(PageMemoryState state)
    {
        lock (_gate)
        {
            _current = state;
            var json = new JsonObject { ["place"] = state.Place, ["resetSeen"] = state.ResetSeen }.ToJsonString();
            var temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
    }

    /// <summary>The message the page reads, for <see cref="Current"/>.</summary>
    public string Message() => Message(Current);

    internal static string Message(PageMemoryState state) =>
        new JsonObject
        {
            ["type"] = Type,
            ["data"] = new JsonObject { ["place"] = state.Place, ["resetSeen"] = state.ResetSeen },
        }.ToJsonString();

    private static PageMemoryState Read(string path)
    {
        try
        {
            if (!File.Exists(path)) return PageMemoryState.Empty;
            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return PageMemoryState.Empty;
            return new PageMemoryState(Text(root, "place"), Text(root, "resetSeen"));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return PageMemoryState.Empty;
        }
    }

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
