# Dot-sourced by Test-ReleaseDescriptor.ps1 (the CI entry point), release.yml's "Publish selected
# plugins" step, and Test-ReleaseDescriptor.Tests.ps1 (fixture-driven checks with no file I/O) — so
# the plugin allowlist and the validation rules built on it are pinned in exactly one place.

. "$PSScriptRoot/ChangelogEntry.ps1"

# Every entry here is also a `src/<name>` project directory by convention; release.yml relies on
# that to build its publish path map without hand-duplicating this list.
#
# SignaturePlugin and ItemTrackerPlugin are the releasable plugins. MissionPlugin and RefineryPlugin
# still exist under src/ but are frozen proofs of concept outside OcrxPlugins.slnx — nothing builds or
# tests them, so they must not be selectable by a release descriptor. Add a name here (and to
# $shortNames below) only together with its solution and test entries.
#
# SignaturePluginPreview is the Star Citizen 5 preview of SignaturePlugin (tasks/TASK-SIG-SC5-00): the same
# sources built as a separate plugin, covered by SignaturePlugin.Tests.
$script:AllowedPlugins = @('SignaturePlugin', 'SignaturePluginPreview', 'ItemTrackerPlugin')

# Allow-listed but barred from the stable channel. A stable release becomes GitHub's repo-wide
# `releases/latest`; one that carries no SignaturePlugin zip would 404 the
# `releases/latest/download/SignaturePlugin-win-x64.zip` URL SignaturePlugin's update detection reads.
# A plugin leaves this list only once every plugin has its own update URL (see RELEASING.md).
#
# SignaturePluginPreview stays here for good: at Star Citizen 5's release its code ships as the stable
# SignaturePlugin instead, and the preview is retired.
$script:PreviewOnlyPlugins = @('ItemTrackerPlugin', 'SignaturePluginPreview')

function Get-LatestStableTag {
    # The highest vMAJOR.MINOR.PATCH among $Tags, or $null when there is none. Compared as versions, not
    # as strings (v2.10.0 > v2.9.0) and not by release date, so the answer does not depend on the order
    # `gh release list` happens to return. Previews and anything else that is not a plain stable tag are
    # ignored.
    param([AllowEmptyCollection()] [string[]]$Tags = @())

    $stable = @($Tags | Where-Object { $_ -cmatch '^v\d+\.\d+\.\d+$' })
    if ($stable.Count -eq 0) { return $null }
    return ($stable | Sort-Object { [version]$_.Substring(1) } -Descending | Select-Object -First 1)
}

function Test-ReleaseDescriptorVersion {
    # A stable tag must move the version forward by at least what its changes call for, with the same
    # convention as ocrx-engine's changelog fragments: an `Added` entry is a minor bump at least; Changed,
    # Fixed and Removed are a patch bump at least. Nothing here is "breaking" yet — no `!` marker, so a
    # major bump is never required, only allowed.
    param(
        [Parameter(Mandatory)] [string]$Tag,
        [Parameter(Mandatory)] [string]$LatestStableTag,
        [Parameter(Mandatory)] [AllowEmptyCollection()] [string[]]$Kinds
    )

    $new = [version]$Tag.Substring(1)
    $old = [version]$LatestStableTag.Substring(1)

    if ($new.Major -gt $old.Major) { $actual = 'major' }
    elseif ($new.Major -lt $old.Major) { $actual = $null }
    elseif ($new.Minor -gt $old.Minor) { $actual = 'minor' }
    elseif ($new.Minor -lt $old.Minor) { $actual = $null }
    elseif ($new.Build -gt $old.Build) { $actual = 'patch' }
    else { $actual = $null }

    if ($null -eq $actual) {
        throw "Tag $Tag must be strictly greater than the latest stable release $LatestStableTag."
    }

    $required = if ($Kinds -ccontains 'Added') { 'minor' } else { 'patch' }
    $rank = @{ patch = 1; minor = 2; major = 3 }
    if ($rank[$actual] -lt $rank[$required]) {
        throw "Tag $Tag is only a $actual bump over $LatestStableTag, but its changes need at least a $required bump (an 'Added' entry is a minor change; Changed, Fixed and Removed are patch changes)."
    }
}

function Test-ReleaseDescriptorManifest {
    # $LatestStableTag, when given, also checks the tag against the last stable release. Callers that have
    # no release list to hand (the fixture tests) omit it and get the shape checks alone.
    param(
        [Parameter(Mandatory)] $Manifest,
        [Parameter(Mandatory)] [string]$Tag,
        [string]$LatestStableTag
    )

    if ($Manifest.tag -cne $Tag) { throw "Descriptor tag '$($Manifest.tag)' does not match '$Tag'." }
    if ($Manifest.channel -notin @('stable', 'preview')) { throw "channel must be 'stable' or 'preview'." }
    if ([string]::IsNullOrWhiteSpace($Manifest.notes)) { throw 'notes must be non-empty.' }

    # `changes` is the release's changelog: one-line `Kind: text` entries the engine shows the user before
    # an update (see ChangelogEntry.ps1). Required on a stable release, so a stable release never ships
    # with nothing to say; optional on a preview. Only the descriptor being released is checked, so the
    # descriptors that predate the field stay valid history.
    $hasChanges = $null -ne $Manifest.PSObject.Properties['changes']
    $changes = if ($hasChanges) { @($Manifest.changes) } else { @() }
    if ($Manifest.channel -eq 'stable' -and $changes.Count -eq 0) {
        throw 'changes must list at least one "Kind: text" entry for a stable release.'
    }
    $seenChanges = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $kinds = [System.Collections.Generic.List[string]]::new()
    foreach ($change in $changes) {
        if ($change -isnot [string]) { throw 'every changes entry must be a string.' }
        $entry = ConvertFrom-ChangelogEntry -Entry $change -Source 'changes'
        if (-not $seenChanges.Add("$($entry.Kind)|$($entry.Text)")) { throw "changes lists '$change' twice." }
        $kinds.Add($entry.Kind)
    }

    $plugins = @($Manifest.plugins)
    if ($plugins.Count -eq 0) { throw 'plugins must contain at least one plugin.' }
    if (($plugins | Select-Object -Unique).Count -ne $plugins.Count) { throw 'plugins must not contain duplicates.' }
    if (($plugins | Where-Object { $_ -notin $script:AllowedPlugins }).Count -gt 0) { throw 'plugins contains an unknown plugin.' }

    if ($Manifest.channel -eq 'stable') {
        if ($Tag -notmatch '^v\d+\.\d+\.\d+$') { throw 'Stable tags must be v<major>.<minor>.<patch>.' }
        $previewOnly = @($plugins | Where-Object { $_ -in $script:PreviewOnlyPlugins })
        if ($previewOnly.Count -gt 0) { throw "$($previewOnly -join ', ') may only ship on the preview channel (see RELEASING.md)." }
        if ($LatestStableTag) {
            Test-ReleaseDescriptorVersion -Tag $Tag -LatestStableTag $LatestStableTag -Kinds $kinds.ToArray()
        }
    }
    else {
        # A preview tag names the one plugin it ships, so a preview cannot bundle two.
        if ($plugins.Count -ne 1) { throw 'A preview release must select exactly one plugin.' }
        $shortNames = @{ SignaturePlugin = 'signature'; SignaturePluginPreview = 'signature'; ItemTrackerPlugin = 'itemtracker' }
        $expected = '^v\d+\.\d+\.\d+-' + $shortNames[$plugins[0]] + '-(alpha|beta|rc)\.\d+$'
        if ($Tag -notmatch $expected) { throw "Preview tag '$Tag' must identify the selected plugin and stage." }
    }
}
