using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.ViewData;

namespace ItemTrackerPlugin.Page;

/// <summary>
/// What the page receives: the view document wrapped as <c>{ "type": "ocrx:view-data",
/// "data": ... }</c>, the shape <c>view/main.js</c> reads. It goes to the page through the engine's
/// relay, which caps one message at <see cref="Ocrx.Sdk.PluginPage.MaxMessageBytes"/> (1 MiB); every
/// move kept per item is sent, since the whole history of a real install measured 129 KB (2026-12-12).
/// </summary>
internal static class ViewMessage
{
    internal const string Type = "ocrx:view-data";

    public static string From(TrackerState.Snapshot snapshot) => Wrap(ViewDocument.Build(snapshot));

    internal static string Wrap(JsonObject document) =>
        new JsonObject { ["type"] = Type, ["data"] = document }.ToJsonString();
}
