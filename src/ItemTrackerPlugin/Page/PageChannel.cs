using System.Text;
using System.Text.Json;
using Ocrx.Sdk;

namespace ItemTrackerPlugin.Page;

/// <summary>
/// The plugin's side of its page: every message for the page goes through here, whatever thread hands it
/// over. <see cref="Post"/> is state the SDK keeps and replays to a page that opens later (the view
/// document, the settings in effect); <see cref="Send"/> is a one-shot answer a page that opens later must
/// not see (the folder picker's result).
/// <para>
/// The SDK's calls are asynchronous, and the snapshot and the Settings tab publish from their own threads
/// under their own locks, so each write is chained after the one before instead of being awaited by the
/// caller: a slow pipe never holds a caller's lock. State is latest-wins per top-level <c>"type"</c>: a
/// post whose type already waits in the queue replaces that waiting copy in its place, so a burst of
/// ledger rebuilds (each a document of about 130 KB on a real install) while the pipe is slow writes the
/// newest document once instead of every stale one in turn. Writes of one type stay in order; the types
/// are independent states, so one type's newer copy may reach the page before another type posted in
/// between. One-shot messages are never merged. A write that fails costs that message and is logged;
/// nothing here throws.
/// </para>
/// </summary>
internal sealed class PageChannel
{
    private readonly IPluginServices _services;
    private readonly Func<string, bool, Task> _write;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, string> _waiting = new(StringComparer.Ordinal);
    private Task _tail = Task.CompletedTask;

    public PageChannel(IPluginServices services)
        : this(services, null)
    {
    }

    /// <summary>For tests: <paramref name="write"/> stands in for the SDK call (json, retained).</summary>
    internal PageChannel(IPluginServices services, Func<string, bool, Task>? write)
    {
        _services = services;
        _write = write ?? ((json, retained) => retained ? _services.PostToPageAsync(json) : _services.SendToPageAsync(json));
    }

    /// <summary>Kept as the page's current state of the message's <c>"type"</c>, and sent now if a page is open.</summary>
    public void Post(string json)
    {
        var type = TopLevelType(json);
        lock (_gate)
        {
            if (type is null)
                ChainLocked(() => WriteAsync(json, retained: true));
            else if (_waiting.TryAdd(type, json))
                ChainLocked(() => WriteAsync(TakeWaiting(type), retained: true));
            else
                _waiting[type] = json;
        }
    }

    /// <summary>Sent now if a page is open, and never again.</summary>
    public void Send(string json)
    {
        lock (_gate) ChainLocked(() => WriteAsync(json, retained: false));
    }

    /// <summary>Completes once every message handed over so far has been written or dropped.</summary>
    public Task Drained
    {
        get { lock (_gate) return _tail; }
    }

    /// <summary>Called under <see cref="_gate"/>, which orders the chain.</summary>
    private void ChainLocked(Func<Task> write) =>
        _tail = _tail.ContinueWith(_ => write(), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();

    private string TakeWaiting(string type)
    {
        lock (_gate)
        {
            _waiting.Remove(type, out var json);
            return json!;
        }
    }

    private async Task WriteAsync(string json, bool retained)
    {
        try
        {
            await _write(json, retained);
        }
        catch (ArgumentException ex)
        {
            // Over the relay's size cap (or not JSON, which would be a bug here): the page keeps what it showed.
            _services.Log($"ItemTrackerPlugin: a message for the page was refused ({Encoding.UTF8.GetByteCount(json)} bytes, "
                + $"limit {PluginPage.MaxMessageBytes}): {ex.Message}");
        }
        catch (Exception ex)
        {
            _services.Log($"ItemTrackerPlugin: could not send a message to the page: {ex.Message}");
        }
    }

    /// <summary>
    /// The message's top-level <c>"type"</c>, the key the SDK keeps state under, or null when there is
    /// none (such a message is written as it is and the SDK refuses it). Only the top level is read: a
    /// nested value is skipped, not parsed into objects.
    /// </summary>
    internal static string? TopLevelType(string json)
    {
        try
        {
            var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json));
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject) return null;
            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isType = reader.ValueTextEquals("type"u8);
                if (!reader.Read()) return null;
                if (isType) return reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
                reader.Skip();
            }
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
