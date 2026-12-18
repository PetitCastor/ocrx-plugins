using Ocrx.Sdk;

namespace SignaturePlugin;

/// <summary>Finds the optional overlay sink every overlay setting styles.</summary>
internal static class OverlayOutput
{
    /// <summary>The first <c>overlay</c> output's spec, or null when the user removed the overlay
    /// from config.json — in which case every overlay setting has nothing to style.</summary>
    public static OverlaySpec? Find(SignaturePluginConfig config) =>
        config.Outputs
            .FirstOrDefault(output => string.Equals(output.Type, "overlay", StringComparison.OrdinalIgnoreCase))
            ?.Overlay;
}
