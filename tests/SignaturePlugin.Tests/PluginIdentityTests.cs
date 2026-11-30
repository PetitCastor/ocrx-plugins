using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace SignaturePlugin.Tests;

/// <summary>
/// <see cref="PluginIdentity.DataDirectoryName"/> and <see cref="SignaturePlugin.Name"/> are switched on the
/// same symbol but written separately (the catalog check scans for the literal <c>Name</c>), so these keep
/// them from drifting apart in both builds.
/// </summary>
public class PluginIdentityTests
{
    [Fact]
    public void DataDirectoryIsNamedAfterThePlugin()
    {
        Assert.Equal(PluginIdentity.DataDirectoryName, new SignaturePlugin().Name);
    }

    [Fact]
    public void StableBuildKeepsTheStableIdentity()
    {
        // The stable plugin's config and table live under this folder on every existing install, and the
        // stable catalog entry's clientName is this name: neither may change.
        Assert.Equal("SignaturePlugin", new SignaturePlugin().Name);
        Assert.EndsWith(
            Path.Combine("OCRX", "SignaturePlugin", "signature-table.json"),
            SignatureTable.GetUserFilePath(),
            StringComparison.Ordinal);
    }

    /// <summary>
    /// This test project only ever compiles the stable build, so the preview's pair is checked in the
    /// source: the first string literal under <c>#if SIGNATURE_PREVIEW</c> must be the same in both files.
    /// </summary>
    [Fact]
    public void PreviewBuildNamesItsFolderAfterItsClientName()
    {
        var name = PreviewLiteral("SignaturePlugin.cs");

        Assert.Equal("SignaturePluginPreview", name);
        Assert.Equal(name, PreviewLiteral("PluginIdentity.cs"));
    }

    private static string PreviewLiteral(string fileName)
    {
        var source = File.ReadAllText(Path.Combine(SourceDirectory(), fileName));
        var match = Regex.Match(source, @"#if SIGNATURE_PREVIEW\s[^""#]*""(?<value>[^""]+)""");
        Assert.True(match.Success, $"{fileName} has no string literal under #if SIGNATURE_PREVIEW.");
        return match.Groups["value"].Value;
    }

    private static string SourceDirectory([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "src", "SignaturePlugin"));
}
