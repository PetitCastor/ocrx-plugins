using Ocrx.Contracts;
using Ocrx.Sdk;
using Ocrx.Sdk.Forms;
using Ocrx.Sdk.Testing;
using Xunit;

namespace SignaturePlugin.Tests;

// SignaturePlugin as the first consumer of the generic settings SDK: it projects its overlay shape,
// font, colours and position as SELECT fields, size, opacity and scan area as sliders, and applies an
// edit to any of them entirely in-process. These assert the projection, the live rebuild-and-persist,
// and that a bad or unowned value changes nothing.
public class SignaturePluginSettingsTests
{
    [Fact]
    public async Task Connect_publishes_every_setting_carrying_the_current_values()
    {
        var (config, path) = TempConfig("""
            "overlayFont": "rajdhani",
            """);
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await plugin.OnConnectedAsync(services, default);

        Assert.Equal(
            ("default", "rajdhani", "default", "100", "88", OverlayPositions.TopCenter, "100"),
            (Value(services, "overlayShape"), Value(services, "overlayFont"), Value(services, "overlayColor"),
             Value(services, "overlayScale"), Value(services, "overlayOpacity"), Value(services, "position"),
             Value(services, "roiScale")));
    }

    [Fact]
    public async Task Scan_area_edit_grows_the_counter_rect_pushes_it_and_leaves_the_overlay_alone()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "roiScale", "150");

        var pushed = Assert.Single(Assert.Single(services.UpdatedRois));
        Assert.Equal(new RoiRect(1264, 443, 105, 66), pushed.Rect);
        Assert.Equal(Rois.Counter.Scale, pushed.Scale);
        Assert.Same(services.UpdatedRois[0], plugin.Rois);
        Assert.Empty(services.Rebuilt); // the overlay window is not torn down for a crop change
        Assert.Equal("150", Value(services, "roiScale"));
        Assert.Equal(150, PluginConfig.Load<SignaturePluginConfig>(path).RoiScale);

        await Apply(plugin, services, "roiScale", "100");
        Assert.Equal(Rois.Counter, Assert.Single(services.UpdatedRois[1]));
    }

    [Fact]
    public void A_saved_scan_area_is_in_the_rect_the_host_subscribes_at_connect()
    {
        var (config, path) = TempConfig();
        config.RoiScale = 125;

        var plugin = new SignaturePlugin(null, config, path);

        Assert.Equal(RoiScales.Apply(Rois.Counter, 125), Assert.Single(plugin.Rois));
    }

    [Theory]
    [InlineData("99")]
    [InlineData("201")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task Scan_area_outside_the_slider_range_is_rejected(string value)
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "roiScale", value);

        Assert.Empty(services.UpdatedRois);
        Assert.Equal(100, PluginConfig.Load<SignaturePluginConfig>(path).RoiScale);
    }

    [Fact]
    public async Task Size_edit_shrinks_the_live_overlay_and_persists_only_the_percentage()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayScale", "50");

        var rebuilt = Overlay(Assert.IsType<SignaturePluginConfig>(Assert.Single(services.Rebuilt)));
        Assert.Equal(210, rebuilt.Width);
        Assert.Equal(44, rebuilt.Height);
        Assert.Equal(12, rebuilt.FontSize);
        Assert.Equal("50", Value(services, "overlayScale"));

        // The base overlay on disk keeps its full size, so moving the slider back up restores it.
        var reloaded = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal(50, reloaded.OverlayScale);
        Assert.Equal(560, Overlay(reloaded).Width);
        Assert.Equal(88, Overlay(reloaded).Height);

        await Apply(plugin, services, "overlayScale", "100");
        Assert.Equal(420, Overlay((SignaturePluginConfig)services.Rebuilt[1]).Width);
        Assert.Equal(88, Overlay((SignaturePluginConfig)services.Rebuilt[1]).Height);
    }

    [Theory]
    [InlineData("49")]
    [InlineData("101")]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData("75.5")]
    public async Task Size_outside_the_slider_range_is_rejected(string value)
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayScale", value);

        Assert.Empty(services.Rebuilt);
        Assert.Equal(100, PluginConfig.Load<SignaturePluginConfig>(path).OverlayScale);
    }

    [Fact]
    public async Task Size_and_font_compose_on_the_font_dimensions()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayScale", "50");
        await Apply(plugin, services, "overlayFont", OverlayFonts.Rajdhani);

        var rebuilt = Overlay((SignaturePluginConfig)services.Rebuilt[1]);
        Assert.Equal(225, rebuilt.Width); // Rajdhani's 450 at 50%, not the default pill's 210
        Assert.Equal(14, rebuilt.FontSize);
    }

    [Fact]
    public async Task Valid_font_apply_rebuilds_the_live_overlay_republishes_and_persists_the_font()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayFont", OverlayFonts.Rajdhani);

        // Live rebuild carries the styled overlay...
        var rebuilt = Assert.IsType<SignaturePluginConfig>(Assert.Single(services.Rebuilt));
        Assert.Equal("Rajdhani SemiBold", Overlay(rebuilt).FontFamily);
        Assert.Equal(76, Overlay(rebuilt).Height);

        // ...the panel gets the new value...
        Assert.Equal(OverlayFonts.Rajdhani, Value(services, "overlayFont"));

        // ...and only the font id persists: the base overlay preset is untouched on disk, so a later
        // switch has a clean preset to rebuild from.
        var reloaded = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal(OverlayFonts.Rajdhani, reloaded.OverlayFont);
        Assert.Equal("Segoe UI", Overlay(reloaded).FontFamily);
        Assert.Equal(88, Overlay(reloaded).Height);
    }

    [Fact]
    public async Task Switching_back_to_the_default_font_rebuilds_a_clean_overlay()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayFont", OverlayFonts.Rajdhani);
        await Apply(plugin, services, "overlayFont", OverlayFonts.Default);

        Assert.Equal(2, services.Rebuilt.Count);
        Assert.Equal("Rajdhani SemiBold", Overlay((SignaturePluginConfig)services.Rebuilt[0]).FontFamily);
        // The second rebuild resets to the base preset rather than keeping Rajdhani — proof the style
        // is derived from a pristine base every time, not mutated cumulatively.
        Assert.Equal("Segoe UI", Overlay((SignaturePluginConfig)services.Rebuilt[1]).FontFamily);
        Assert.Equal(OverlayFonts.Default, PluginConfig.Load<SignaturePluginConfig>(path).OverlayFont);
    }

    [Fact]
    public async Task Shape_edit_sets_the_corner_radius()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayShape", "rounded");
        await Apply(plugin, services, "overlayShape", "square");
        await Apply(plugin, services, "overlayShape", "default");

        Assert.Equal([6, 0, 16], services.Rebuilt.Select(rebuilt => Overlay((SignaturePluginConfig)rebuilt).CornerRadius));
        Assert.Equal(OverlayShapes.Default, PluginConfig.Load<SignaturePluginConfig>(path).OverlayShape);
    }

    [Fact]
    public async Task Colour_edit_paints_text_background_and_outline()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayColor", "citizen");

        var rebuilt = Overlay(Assert.IsType<SignaturePluginConfig>(Assert.Single(services.Rebuilt)));
        Assert.Equal(("#B8F2FF", "#071D2B", "#32BDE6", 2),
            (rebuilt.ForegroundColor, rebuilt.BackgroundColor, rebuilt.BorderColor, rebuilt.BorderWidth));
        Assert.Equal(OverlayColors.Citizen, PluginConfig.Load<SignaturePluginConfig>(path).OverlayColor);
    }

    [Fact]
    public async Task Opacity_edit_sets_the_background_alpha_and_persists_the_percentage()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayOpacity", "50");

        Assert.Equal(128, Overlay(Assert.IsType<SignaturePluginConfig>(Assert.Single(services.Rebuilt))).BackgroundAlpha);
        Assert.Equal("50", Value(services, "overlayOpacity"));
        Assert.Equal(50, PluginConfig.Load<SignaturePluginConfig>(path).OverlayOpacity);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("101")]
    [InlineData("abc")]
    [InlineData("")]
    public async Task Opacity_outside_the_slider_range_is_rejected(string value)
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayOpacity", value);

        Assert.Empty(services.Rebuilt);
        Assert.Equal(OverlayOpacities.Default, PluginConfig.Load<SignaturePluginConfig>(path).OverlayOpacity);
    }

    /// <summary>
    /// A font hand-typed into config.json that this version does not know is shown and applied as the
    /// default, and the next edit writes a known value back.
    /// </summary>
    [Fact]
    public async Task An_unknown_saved_font_shows_as_the_default_and_an_edit_still_applies()
    {
        var (config, path) = TempConfig("""
            "overlayFont": "comic",
            """);
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await plugin.OnConnectedAsync(services, default);
        Assert.Equal(OverlayFonts.Default, Value(services, "overlayFont"));

        await Apply(plugin, services, "overlayShape", "square");

        Assert.Equal("Segoe UI", Overlay(Assert.IsType<SignaturePluginConfig>(Assert.Single(services.Rebuilt))).FontFamily);
        Assert.Equal(OverlayFonts.Default, PluginConfig.Load<SignaturePluginConfig>(path).OverlayFont);
    }

    [Fact]
    public async Task Re_applying_the_current_font_republishes_without_rebuilding()
    {
        var (config, path) = TempConfig(RajdhaniFont);
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayFont", OverlayFonts.Rajdhani);

        // No rebuild — re-drawing the overlay for a no-op change would flicker it — but the panel is
        // still refreshed with the current value.
        Assert.Empty(services.Rebuilt);
        Assert.Equal(OverlayFonts.Rajdhani, Value(services, "overlayFont"));
    }

    [Fact]
    public async Task Apply_preserves_unrelated_sinks_and_base_settings()
    {
        var dir = Directory.CreateTempSubdirectory("sigplugin-settings").FullName;
        var path = System.IO.Path.Combine(dir, "config.json");
        File.WriteAllText(path, """
            {
              "pipeName": "Custom.Pipe",
              "saveDebugFrames": true,
              "outputs": [
                { "type": "json", "path": "captures/out.jsonl", "recordClears": true },
                { "type": "overlay", "overlay": { "template": "{cluster}", "backgroundColor": "#111827" } }
              ]
            }
            """);
        var config = PluginConfig.Load<SignaturePluginConfig>(path);
        var plugin = new SignaturePlugin(null, config, path);

        await Apply(plugin, new FakePluginServices(), "overlayColor", "retro");

        var reloaded = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal(OverlayColors.Retro, reloaded.OverlayColor);
        Assert.Equal("Custom.Pipe", reloaded.PipeName);
        Assert.True(reloaded.SaveDebugFrames);
        var json = reloaded.Outputs.Single(output => string.Equals(output.Type, "json", StringComparison.OrdinalIgnoreCase));
        Assert.True(json.RecordClears);
        Assert.EndsWith("out.jsonl", json.Path);
        // The relative spelling survives the round-trip rather than being rewritten absolute on disk.
        var rawPath = ReadRawPath(path, "json");
        Assert.NotNull(rawPath);
        Assert.False(System.IO.Path.IsPathRooted(rawPath));
    }

    [Theory]
    [InlineData("overlayShape", "")]
    [InlineData("overlayFont", "   ")]
    [InlineData("overlayColor", "")]
    public async Task Blank_value_is_rejected_not_coerced_to_default(string id, string blank)
    {
        var (config, path) = TempConfig("""
            "overlayShape": "square",
            "overlayFont": "rajdhani",
            "overlayColor": "retro",
            """);
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, id, blank);

        Assert.Empty(services.Rebuilt);
        var reloaded = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal((OverlayShapes.Square, OverlayFonts.Rajdhani, OverlayColors.Retro),
            (reloaded.OverlayShape, reloaded.OverlayFont, reloaded.OverlayColor));
    }

    [Fact]
    public async Task Invalid_value_preserves_the_current_font_and_touches_nothing()
    {
        var (config, path) = TempConfig(RajdhaniFont);
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "overlayFont", "comic");

        Assert.Empty(services.Rebuilt);
        Assert.Equal(OverlayFonts.Rajdhani, config.OverlayFont);
        Assert.Equal(OverlayFonts.Rajdhani, PluginConfig.Load<SignaturePluginConfig>(path).OverlayFont);
    }

    [Theory]
    [InlineData("someOtherPlugin.knob", "on")]
    [InlineData("overlayTheme", "citizen")] // the retired setting, from a panel drawn before the update
    public async Task An_edit_for_an_unowned_id_is_a_silent_no_op(string id, string value)
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, id, value);

        Assert.Empty(services.Rebuilt);
        Assert.Empty(services.Logs);
        Assert.Equal(OverlayFonts.Default, config.OverlayFont);
    }

    [Fact]
    public async Task Valid_position_apply_rebuilds_republishes_and_persists_the_position()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "position", "bottomright");

        var rebuilt = Assert.IsType<SignaturePluginConfig>(Assert.Single(services.Rebuilt));
        Assert.Equal(OverlayAnchor.BottomRight, Overlay(rebuilt).Anchor);
        Assert.Equal("bottomright", Value(services, "position"));

        var reloaded = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal("bottomright", reloaded.Position);
    }

    [Fact]
    public async Task Invalid_position_preserves_the_current_position_and_touches_nothing()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "position", "offscreen");

        Assert.Empty(services.Rebuilt);
        Assert.Equal(OverlayPositions.TopCenter, config.Position);
    }

    [Fact]
    public async Task Position_only_apply_preserves_the_current_nondefault_font()
    {
        var (config, path) = TempConfig(RajdhaniFont);
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await Apply(plugin, services, "position", "bottomright");

        var rebuilt = Assert.IsType<SignaturePluginConfig>(Assert.Single(services.Rebuilt));
        // The font and the box it sizes survive a position-only change...
        Assert.Equal("Rajdhani SemiBold", Overlay(rebuilt).FontFamily);
        Assert.Equal(76, Overlay(rebuilt).Height);
        // ...while the anchor moves to the newly applied position.
        Assert.Equal(OverlayAnchor.BottomRight, Overlay(rebuilt).Anchor);

        var reloaded = PluginConfig.Load<SignaturePluginConfig>(path);
        Assert.Equal(OverlayFonts.Rajdhani, reloaded.OverlayFont);
        Assert.Equal("bottomright", reloaded.Position);
    }

    [Fact]
    public async Task Apply_forces_the_overlay_to_redraw_even_when_the_reading_is_unchanged()
    {
        var (config, path) = TempConfig();
        var plugin = new SignaturePlugin(null, config, path);
        var services = new FakePluginServices();

        await plugin.OnTickAsync(Tick("3600", services), default);
        Assert.Single(services.Emitted);

        await Apply(plugin, services, "overlayFont", OverlayFonts.Rajdhani);

        // Same signature as before the apply. Without clearing the dedupe cache after the rebuild,
        // EmitObservation would see it as unchanged and skip emitting — leaving the freshly rebuilt
        // overlay window blank, since it never received its first Show() call.
        await plugin.OnTickAsync(Tick("3600", services), default);

        Assert.Equal(2, services.Emitted.Count);
    }

    private static TickContext Tick(string counterText, FakePluginServices services) =>
        TickContext.ForTesting(new TickDataBuilder().Text("counter", counterText).Build(), services);

    private const string RajdhaniFont = """
        "overlayFont": "rajdhani",
        """;

    private static readonly HashSet<string> IntFields = ["overlayScale", "overlayOpacity", "roiScale"];

    private static int _seq;

    /// <summary>One edit committed on the page's form, as the page sends it.</summary>
    private static Task Apply(SignaturePlugin plugin, FakePluginServices services, string field, string value)
    {
        var json = IntFields.Contains(field) && int.TryParse(value, out var number)
            ? number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : System.Text.Json.JsonSerializer.Serialize(value);
        return services.SendPageMessageAsync(plugin,
            $$"""{"type":"ocrx.settings.edit","page":"t","seq":{{Interlocked.Increment(ref _seq)}},"field":"{{field}}","value":{{json}}}""");
    }

    /// <summary>The value the page's form shows for a field, as text.</summary>
    private static string Value(FakePluginServices services, string id)
    {
        var message = services.PageState.Select(m => System.Text.Json.Nodes.JsonNode.Parse(m)!)
            .Last(m => m["type"]?.GetValue<string>() == SettingsPage.FieldsMessageType);
        return message["fields"]!.AsArray().SelectMany(g => g!["fields"]!.AsArray())
            .Single(f => f!["id"]!.GetValue<string>() == id)!["value"]!.ToString();
    }

    // The path string exactly as persisted on disk, before Load resolves it against the config dir —
    // so a test can prove Save wrote the relative spelling back rather than an absolute path.
    private static string? ReadRawPath(string configPath, string type)
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(configPath));
        foreach (var output in document.RootElement.GetProperty("outputs").EnumerateArray())
            if (string.Equals(output.GetProperty("type").GetString(), type, StringComparison.OrdinalIgnoreCase))
                return output.TryGetProperty("path", out var path) ? path.GetString() : null;
        return null;
    }

    private static OverlaySpec Overlay(SignaturePluginConfig config) =>
        config.Outputs.First(output => string.Equals(output.Type, "overlay", StringComparison.OrdinalIgnoreCase)).Overlay!;

    /// <param name="settings">Extra top-level JSON properties, each ending in a comma.</param>
    private static (SignaturePluginConfig Config, string Path) TempConfig(string settings = "")
    {
        var dir = Directory.CreateTempSubdirectory("sigplugin-settings").FullName;
        var path = System.IO.Path.Combine(dir, "config.json");
        File.WriteAllText(path, $$"""
            {
              "pipeName": "OCRX.Engine",
              {{settings}}
              "outputs": [
                { "type": "overlay", "overlay": { "template": "{cluster}", "backgroundColor": "#111827" } }
              ]
            }
            """);
        return (PluginConfig.Load<SignaturePluginConfig>(path), path);
    }
}
