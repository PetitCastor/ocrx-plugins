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
# $PluginShortNames below) only together with its solution and test entries.
$script:AllowedPlugins = @('SignaturePlugin', 'ItemTrackerPlugin')

# Every plugin has its own version line, so every tag names the plugin it ships: stable
# `v1.0.0-itemtracker`, preview `v1.1.0-itemtracker-alpha.1`. One repository holds every plugin's
# releases, and without the name two plugins would compete for the same tag (v1.0.0 to v1.0.16 are
# already SignaturePlugin's). Nothing depends on GitHub's repo-wide `releases/latest` either: each
# plugins.json entry pins its own plugin's release (see RELEASING.md).
$script:PluginShortNames = @{ SignaturePlugin = 'signature'; ItemTrackerPlugin = 'itemtracker' }

# Before each plugin had its own version line, stable tags were plain vX.Y.Z and every one of them
# shipped SignaturePlugin. They remain SignaturePlugin's history: its next stable release is compared
# with them and builds its changelog on theirs.
$script:LegacyStablePlugin = 'SignaturePlugin'

function Get-StableTagPattern {
    # The shape of a stable tag of $Plugin, or $null for a plugin that is not allow-listed.
    param([Parameter(Mandatory)] [AllowEmptyString()] [string]$Plugin)

    if (-not $script:PluginShortNames.ContainsKey($Plugin)) { return $null }
    return '^v\d+\.\d+\.\d+-' + $script:PluginShortNames[$Plugin] + '\z'
}

function Test-StableTagOfPlugin {
    # Whether $Tag is a stable release of $Plugin, the legacy plain tags included for SignaturePlugin.
    param([Parameter(Mandatory)] [string]$Tag, [Parameter(Mandatory)] [AllowEmptyString()] [string]$Plugin)

    $pattern = Get-StableTagPattern -Plugin $Plugin
    if ($null -eq $pattern) { return $false }
    if ($Tag -cmatch $pattern) { return $true }
    return $Plugin -ceq $script:LegacyStablePlugin -and $Tag -cmatch '^v\d+\.\d+\.\d+\z'
}

function Get-TagVersion {
    # The numeric MAJOR.MINOR.PATCH of a tag, whatever its suffix: v1.0.0-itemtracker is 1.0.0.
    param([Parameter(Mandatory)] [string]$Tag)

    if ($Tag -notmatch '^v(\d+\.\d+\.\d+)') { throw "Tag '$Tag' does not start with v<major>.<minor>.<patch>." }
    return [version]$Matches[1]
}

function Get-LatestStableTag {
    # The highest stable tag of $Plugin among $Tags, or $null when there is none. Compared as versions,
    # not as strings (v2.10.0 > v2.9.0) and not by release date, so the answer does not depend on the
    # order `gh release list` happens to return. Previews, other plugins' tags and anything else are
    # ignored; an unknown plugin has no stable line and gets $null.
    param(
        [AllowEmptyCollection()] [string[]]$Tags = @(),
        [Parameter(Mandatory)] [AllowEmptyString()] [string]$Plugin
    )

    $stable = @($Tags | Where-Object { $_ -and (Test-StableTagOfPlugin -Tag $_ -Plugin $Plugin) })
    if ($stable.Count -eq 0) { return $null }
    return ($stable | Sort-Object { Get-TagVersion -Tag $_ } -Descending | Select-Object -First 1)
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

    $new = Get-TagVersion -Tag $Tag
    $old = Get-TagVersion -Tag $LatestStableTag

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

    # A tag names the one plugin it ships, and each plugin has its own version line, so a release can
    # never bundle two.
    if ($plugins.Count -ne 1) { throw 'A release must select exactly one plugin: each plugin has its own version line (see RELEASING.md).' }
    $short = $script:PluginShortNames[[string]$plugins[0]]

    if ($Manifest.channel -eq 'stable') {
        if ($Tag -cnotmatch (Get-StableTagPattern -Plugin $plugins[0])) {
            throw "Stable tag '$Tag' must be v<major>.<minor>.<patch>-$short, naming the selected plugin."
        }
        # $LatestStableTag is the selected plugin's own latest stable release (Get-LatestStableTag
        # -Plugin); its absence means this is the plugin's first, which any version may start.
        if ($LatestStableTag) {
            Test-ReleaseDescriptorVersion -Tag $Tag -LatestStableTag $LatestStableTag -Kinds $kinds.ToArray()
        }
    }
    else {
        $expected = '^v\d+\.\d+\.\d+-' + $short + '-(alpha|beta|rc)\.\d+\z'
        if ($Tag -cnotmatch $expected) { throw "Preview tag '$Tag' must identify the selected plugin and stage." }
    }
}
