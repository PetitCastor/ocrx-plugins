using Ocrx.Sdk;
using Ocrx.Sdk.Overlay;
using SignaturePlugin;

// The whole lifecycle — connect, subscribe, feed ticks, reconnect, summarise — is the host's; this
// process only supplies the plugin. The host loads config.json itself (PluginHostOptions.ConfigFileName
// defaults to "config.json") for the two settings every plugin has: pipeName and saveDebugFrames.
var table = SignaturePlugin.SignatureTable.LoadUserFile();
var configPath = UserConfig.Ensure();
var config = PluginConfig.Load<SignaturePluginConfig>(configPath);

// A config saved before the overlay settings were split still names a theme, which the load just
// carried over. Saving now drops the key, so a later hand edit of the new settings is not overridden
// by the theme again on the next start.
if (config.ThemeMigrated)
    config.Save(configPath);

// The plugin keeps the pristine base config so a live settings change always rebuilds the overlay from
// a clean preset; the host gets a styled copy so the startup overlay already matches the saved settings.
// Styling a clone rather than `config` itself is what keeps the derived dimensions out of the base.
var styledStartup = config.CloneForSettings<SignaturePluginConfig>(configPath);
OverlayStyle.Apply(styledStartup);

// The overlay sink lives in the opt-in Ocrx.Sdk.Overlay package, so the core SDK cannot
// construct it: an "overlay" output whose factory was never registered here silently routes to a
// no-op sink. Registering it is what makes the config.json entry actually draw. The factory itself
// degrades to a no-op off Windows, so this stays safe on any platform.
var options = new PluginHostOptions { Config = styledStartup, OverlayFactory = new OverlaySinkFactory() };

// The FOV source moves the counter ROI with Star Citizen's field-of-view slider; see StarCitizenFovZoom.
var plugin = new SignaturePlugin.SignaturePlugin(table, config, configPath) { FovSource = new StarCitizenFovSource() };
return await OcrxPluginHost.RunAsync(plugin, args, options);
