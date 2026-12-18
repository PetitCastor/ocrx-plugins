using System.Text.Json.Nodes;
using Ocrx.Sdk;
using Ocrx.Sdk.Forms;
using Ocrx.Sdk.Testing;
using Xunit;

namespace SignaturePlugin.Tests;

// The settings page (OCRX 3.0.0 and later): the SDK's form, published as page state and edited from the
// page. The engine's panel (SignaturePluginSettingsTests) stays for older engines; both apply the same
// way, so these assert the form's fields, an edit from each control, and that the two stay in step.
public class SignaturePluginPageTests
{
    [Fact]
    public void The_plugin_declares_its_page()
    {
        Assert.True(new SignaturePlugin().HasPage);
    }

    [Fact]
    public async Task Connect_publishes_the_form_and_still_the_panel_spec_for_older_engines()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await plugin.OnConnectedAsync(services, default);

        Assert.Single(services.Published);
        var groups = Fields(services);
        Assert.Equal(["overlay", "detection"], groups.Select(g => g!["id"]!.GetValue<string>()));
        Assert.All(groups, g => Assert.Equal("group", g!["kind"]!.GetValue<string>()));
        Assert.DoesNotContain(services.Logs, m => m.Contains("could not send the settings", StringComparison.Ordinal));
    }

    [Fact]
    public void Size_and_scan_area_are_sliders_and_the_selects_offer_the_live_options()
    {
        var (config, path) = TempConfig();
        config.OverlayScale = 73;
        var fields = new SignaturePlugin(null, config, path).CurrentFields();

        var overlay = Assert.IsType<GroupField>(fields[0]);
        var size = Assert.IsType<IntField>(overlay.Fields.Single(f => f.Id == "overlayScale"));
        Assert.Equal((73, OverlayScales.Min, OverlayScales.Max, 1, "%"), (size.Value, size.Min, size.Max, size.Step, size.Unit));
        Assert.Equal(["overlayShape", "overlayFont", "overlayColor", "overlayScale", "overlayOpacity", "position"],
            overlay.Fields.Select(f => f.Id));
        AssertSelect(overlay, "overlayShape", OverlayShapes.Options);
        AssertSelect(overlay, "overlayFont", OverlayFonts.Options);
        AssertSelect(overlay, "overlayColor", OverlayColors.Options);
        var opacity = Assert.IsType<IntField>(overlay.Fields.Single(f => f.Id == "overlayOpacity"));
        Assert.Equal((OverlayOpacities.Default, OverlayOpacities.Min, OverlayOpacities.Max, "%"), (opacity.Value, opacity.Min, opacity.Max, opacity.Unit));
        var position = Assert.IsType<SelectField>(overlay.Fields.Single(f => f.Id == "position"));
        Assert.Equal(OverlayPositions.Options.Select(o => (o.Value, o.Label)), position.Options.Select(o => (o.Value, o.Label)));

        var detection = Assert.IsType<GroupField>(fields[1]);
        var scanArea = Assert.IsType<IntField>(Assert.Single(detection.Fields));
        Assert.Equal(("roiScale", RoiScales.Default, RoiScales.Min, RoiScales.Max, "%"), (scanArea.Id, scanArea.Value, scanArea.Min, scanArea.Max, scanArea.Unit));
    }

    [Fact]
    public async Task A_size_moved_on_the_page_rebuilds_the_overlay_persists_and_updates_both_surfaces()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();
        await plugin.OnConnectedAsync(services, default);

        await Edit(plugin, services, "overlayScale", "75");

        Assert.Contains(services.SentToPage, m => m.Contains("\"error\":null", StringComparison.Ordinal));
        Assert.Single(services.Rebuilt);
        Assert.Equal(75, PluginConfig.Load<SignaturePluginConfig>(path).OverlayScale);
        Assert.Equal("75", services.Published[^1].Fields.Single(f => f.Id == "overlayScale").Value);
        Assert.Equal(75, Field(services, "overlayScale")["value"]!.GetValue<int>());
    }

    [Fact]
    public async Task Shape_font_colour_opacity_and_position_picked_on_the_page_apply()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();
        await plugin.OnConnectedAsync(services, default);

        await Edit(plugin, services, "overlayShape", "\"square\"");
        await Edit(plugin, services, "overlayFont", "\"pressstart2p\"");
        await Edit(plugin, services, "overlayColor", "\"retro\"");
        await Edit(plugin, services, "overlayOpacity", "50");
        await Edit(plugin, services, "position", "\"bottomright\"");

        var saved = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal((OverlayShapes.Square, OverlayFonts.PressStart, OverlayColors.Retro, 50, "bottomright"),
            (saved.OverlayShape, saved.OverlayFont, saved.OverlayColor, saved.OverlayOpacity, saved.Position));
        Assert.Equal(5, services.Rebuilt.Count);
        Assert.Equal("bottomright", Field(services, "position")["value"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_scan_area_moved_on_the_page_pushes_the_crop_and_leaves_the_overlay_alone()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();
        await plugin.OnConnectedAsync(services, default);

        await Edit(plugin, services, "roiScale", "150");

        Assert.Single(services.UpdatedRois);
        Assert.Empty(services.Rebuilt);
        Assert.Equal(150, PluginConfig.Load<SignaturePluginConfig>(path).RoiScale);
    }

    [Theory]
    [InlineData("overlayScale", "40")]
    [InlineData("overlayScale", "\"75\"")]
    [InlineData("overlayShape", "\"oval\"")]
    [InlineData("overlayFont", "\"comic\"")]
    [InlineData("overlayColor", "\"neon\"")]
    [InlineData("overlayOpacity", "101")]
    [InlineData("noSuchSetting", "1")]
    public async Task An_edit_the_form_refuses_changes_nothing(string field, string value)
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();
        await plugin.OnConnectedAsync(services, default);

        await Edit(plugin, services, field, value);

        Assert.DoesNotContain(services.SentToPage, m => m.Contains("\"error\":null", StringComparison.Ordinal));
        Assert.Empty(services.Rebuilt);
        Assert.Empty(services.UpdatedRois);
        Assert.Single(services.Published); // the connect's, and no republish
        var saved = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal((OverlayScales.Default, OverlayShapes.Default, OverlayFonts.Default, OverlayColors.Default, OverlayOpacities.Default),
            (saved.OverlayScale, saved.OverlayShape, saved.OverlayFont, saved.OverlayColor, saved.OverlayOpacity));
    }

    /// <summary>A hand-edited value out of range shows clamped, so the slider never draws off its track.</summary>
    [Fact]
    public void A_saved_value_out_of_range_shows_clamped_on_the_slider()
    {
        var (config, path) = TempConfig();
        config.OverlayScale = 30;
        config.RoiScale = 500;
        var fields = new SignaturePlugin(null, config, path).CurrentFields();

        var all = fields.OfType<GroupField>().SelectMany(g => g.Fields).OfType<IntField>().ToDictionary(f => f.Id, f => f.Value);
        Assert.Equal(OverlayScales.Min, all["overlayScale"]);
        Assert.Equal(RoiScales.Max, all["roiScale"]);
    }

    [Fact]
    public async Task A_value_the_panel_refuses_changes_nothing_on_the_page()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();
        await plugin.OnConnectedAsync(services, default);
        var before = services.PageState.ToList();

        await plugin.OnApplySettings(new ApplySettings([new SettingsValue("overlayColor", "neon")]), services, default);

        Assert.Contains(services.Logs, m => m == "SignaturePlugin: ignoring unknown overlay colour 'neon'.");
        Assert.Equal(before, services.PageState);
        Assert.Empty(services.Rebuilt);
    }

    /// <summary>The panel and the page apply one at a time: neither edit is lost, and the file holds both.</summary>
    [Fact]
    public async Task A_panel_edit_and_a_page_edit_at_once_both_land()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();
        await plugin.OnConnectedAsync(services, default);

        await Task.WhenAll(
            Task.Run(() => plugin.OnApplySettings(new ApplySettings([new SettingsValue("overlayScale", "60")]), services, default)),
            Task.Run(() => Edit(plugin, services, "roiScale", "150")));

        var saved = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal((60, 150), (saved.OverlayScale, saved.RoiScale));
        Assert.Equal(60, Field(services, "overlayScale")["value"]!.GetValue<int>());
        Assert.Equal(150, Field(services, "roiScale")["value"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_edit_from_the_engine_panel_refreshes_an_open_page()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();
        await plugin.OnConnectedAsync(services, default);

        await plugin.OnApplySettings(new ApplySettings([new SettingsValue("overlayScale", "60")]), services, default);

        Assert.Equal(60, Field(services, "overlayScale")["value"]!.GetValue<int>());
    }

    [Fact]
    public async Task A_page_message_that_is_not_the_form_is_logged_and_dropped()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await services.SendPageMessageAsync(plugin, """{"type":"something-else"}""");

        Assert.Contains(services.Logs, m => m.Contains("not a settings edit", StringComparison.Ordinal));
        Assert.Empty(services.Rebuilt);
    }

    [Fact]
    public async Task A_plugin_with_no_config_publishes_no_form_and_refuses_an_edit()
    {
        var plugin = new SignaturePlugin();
        var services = new FakePluginServices();

        await plugin.OnConnectedAsync(services, default);
        await Edit(plugin, services, "overlayScale", "75");

        Assert.DoesNotContain(services.PageState, m => m.Contains(SettingsPage.FieldsMessageType, StringComparison.Ordinal));
        Assert.DoesNotContain(services.SentToPage, m => m.Contains("\"error\":null", StringComparison.Ordinal));
    }

    /// <summary>The page is the SDK sample: the form's files come from the Ocrx.Sdk package, beside it in view/.</summary>
    [Fact]
    public void The_page_is_the_sdk_form_and_its_files_are_built_beside_it()
    {
        var view = Path.Combine(AppContext.BaseDirectory, "view");
        var html = File.ReadAllText(Path.Combine(view, "index.html"));

        Assert.Contains("<div data-ocrx-settings></div>", html, StringComparison.Ordinal);
        foreach (var file in new[] { "ocrx-page.js", "ocrx-settings.js", "ocrx-settings.css" })
        {
            Assert.Contains(file, html, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(view, file)), $"{file} is not in view/ of the build");
        }
    }

    private int _seq;

    private Task Edit(SignaturePlugin plugin, FakePluginServices services, string field, string valueJson) =>
        services.SendPageMessageAsync(plugin,
            $$"""{"type":"ocrx.settings.edit","page":"t","seq":{{Interlocked.Increment(ref _seq)}},"field":"{{field}}","value":{{valueJson}}}""");

    private static JsonArray Fields(FakePluginServices services)
    {
        var message = services.PageState.Select(m => JsonNode.Parse(m)!)
            .Last(m => m["type"]?.GetValue<string>() == SettingsPage.FieldsMessageType);
        return message["fields"]!.AsArray();
    }

    private static void AssertSelect(GroupField group, string id, IReadOnlyList<SettingsOption> live)
    {
        var select = Assert.IsType<SelectField>(group.Fields.Single(f => f.Id == id));
        Assert.Equal(live.Select(o => (o.Value, o.Label)), select.Options.Select(o => (o.Value, o.Label)));
    }

    private static JsonNode Field(FakePluginServices services, string id) =>
        Fields(services).SelectMany(g => g!["fields"]!.AsArray()).Single(f => f!["id"]!.GetValue<string>() == id)!;

    private static (SignaturePluginConfig Config, string Path) TempConfig()
    {
        var dir = Directory.CreateTempSubdirectory("sigplugin-page").FullName;
        var path = System.IO.Path.Combine(dir, "config.json");
        File.WriteAllText(path, """
            {
              "pipeName": "OCRX.Engine",
              "outputs": [
                { "type": "overlay", "overlay": { "template": "{cluster}", "backgroundColor": "#111827" } }
              ]
            }
            """);
        return (PluginConfig.Load<SignaturePluginConfig>(path), path);
    }
}
