using System.Text.Json.Nodes;
using ItemTrackerPlugin.App;
using ItemTrackerPlugin.ViewData;
using ItemTrackerPlugin.Page;

namespace ItemTrackerPlugin.Tests;

public sealed class ViewMessageTests
{
    [Fact]
    public void The_window_gets_the_view_document_wrapped_the_way_the_page_reads_it()
    {
        var message = JsonNode.Parse(ViewMessage.From(TrackerState.Snapshot.Empty))!.AsObject();

        Assert.Equal(["data", "type"], message.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal("ocrx:view-data", message["type"]!.GetValue<string>());
        Assert.Equal(ViewDocument.Schema, message["data"]!["schema"]!.GetValue<int>());
        Assert.True(JsonNode.DeepEquals(ViewDocument.Build(TrackerState.Snapshot.Empty), message["data"]));
    }

    /// <summary>view/main.js matches the same string; a rename on one side only would leave the page blank.</summary>
    [Fact]
    public void The_page_listens_for_the_type_the_plugin_posts()
    {
        var main = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "view", "main.js"));

        Assert.Contains($"\"{ViewMessage.Type}\"", main, StringComparison.Ordinal);
        Assert.Contains("bridge.onMessage((message) => view.receive(message))", main, StringComparison.Ordinal);
    }

    /// <summary>The page loads the SDK's bridge before its own module, and the build puts it beside the page.</summary>
    [Fact]
    public void The_page_loads_the_sdk_bridge_that_the_build_ships_beside_it()
    {
        var view = Path.Combine(AppContext.BaseDirectory, "view");
        var index = File.ReadAllText(Path.Combine(view, "index.html"));

        var bridge = index.IndexOf("<script src=\"ocrx-page.js\"></script>", StringComparison.Ordinal);
        Assert.True(bridge >= 0, "index.html loads ocrx-page.js");
        Assert.True(bridge < index.IndexOf("main.js", StringComparison.Ordinal), "before main.js");
        Assert.True(File.Exists(Path.Combine(view, Ocrx.Sdk.PluginPage.BridgeFile)), "ocrx-page.js is in the build output");
    }

}
