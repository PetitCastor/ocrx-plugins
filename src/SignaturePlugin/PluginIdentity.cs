namespace SignaturePlugin;

/// <summary>
/// Where this build keeps its files under <c>%LOCALAPPDATA%\OCRX</c>. The same sources build two plugins:
/// the stable <c>SignaturePlugin</c> and, through <c>src/SignaturePluginPreview</c> (which defines
/// <c>SIGNATURE_PREVIEW</c>), the Star Citizen 5 preview. Each keeps its own config and signature table, so
/// testing the preview never rewrites the stable plugin's files.
/// </summary>
/// <remarks>
/// The folder is named after the plugin's <see cref="SignaturePlugin.Name"/>, which is switched on the same
/// symbol. That property keeps its own string literals because <c>scripts/Test-PluginCatalog.ps1</c> finds
/// catalog client names by scanning for <c>public string Name => "..."</c>; a test pins the two together.
/// </remarks>
internal static class PluginIdentity
{
#if SIGNATURE_PREVIEW
    public const string DataDirectoryName = "SignaturePluginPreview";
#else
    public const string DataDirectoryName = "SignaturePlugin";
#endif
}
