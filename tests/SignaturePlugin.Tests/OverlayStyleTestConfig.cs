using Ocrx.Sdk;

namespace SignaturePlugin.Tests;

/// <summary>A config holding one overlay output, for the tests of each overlay setting.</summary>
internal static class OverlayStyleTestConfig
{
    public static SignaturePluginConfig With(OverlaySpec overlay, Action<SignaturePluginConfig> set)
    {
        var config = new SignaturePluginConfig { Outputs = [new SinkSpec { Type = "overlay", Overlay = overlay }] };
        set(config);
        return config;
    }
}
