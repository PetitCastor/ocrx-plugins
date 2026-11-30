$ErrorActionPreference = 'Stop'

# Validates plugins.json and plugins.preview.json against the shape the engine's PluginCatalog
# actually enforces (see ocrx-engine's PluginCatalog.TryParse / CatalogEntry). A catalog PR
# is hand-edited and never runs the engine's own tests, so this is the only gate standing between a
# malformed entry and every user's plugin manager. clientName is the exact IPlugin.Name the
# plugin sends in gRPC Hello.ClientName; it is case-sensitive and must not be inferred from the
# catalog display name, or the engine cannot match the plugin's active ROI subscriptions.
#
# The engine treats a preview catalog entry with no (or a wrong) "channel" value as belonging to the
# wrong channel and rejects the WHOLE preview catalog fetch — so plugins.preview.json entries MUST
# carry "channel": "preview" explicitly. plugins.json entries must omit "channel" or say "stable".
#
# Also validates games.json against the shape ocrx-engine's GameCatalog.IsUsable enforces (id,
# name, a reference with positive width/height and an optional scaleMode of "fit" or "height", and
# at least one non-blank windowMatch rule), and
# that every plugin catalog entry's optional "game" field names an id that actually exists there —
# a dangling id degrades silently to RoiReference.Default in the engine, so this is the one place
# that catches the typo before it ships.

function Test-CatalogFile {
    param(
        [Parameter(Mandatory)] [string]$Path,
        [Parameter(Mandatory)] [string]$ExpectedChannel
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "$Path is missing."
    }

    try {
        $parsed = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    }
    catch {
        throw "$Path is not valid JSON."
    }

    # ConvertFrom-Json turns a JSON "[]" into $null, not an empty array — @($null) would wrap that
    # single $null into a one-element array and fail every field check below.
    $entries = if ($null -eq $parsed) { @() } else { @($parsed) }

    $ids = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($entry in $entries) {
        foreach ($field in @('id', 'name', 'clientName', 'description', 'downloadUrl')) {
            if ([string]::IsNullOrWhiteSpace($entry.$field)) {
                throw "$($Path): an entry is missing required field '$field'."
            }
        }

        if ($entry.id -notmatch '^[a-z0-9]([a-z0-9-]*[a-z0-9])?$' -or $entry.id.Length -gt 64) {
            throw "$($Path): id '$($entry.id)' is not a valid kebab-case slug."
        }

        if (-not $ids.Add($entry.id)) {
            throw "$($Path): duplicate id '$($entry.id)'."
        }

        $channel = if ($null -eq $entry.channel) { 'stable' } else { $entry.channel }
        if ($channel -ne $ExpectedChannel) {
            throw "$($Path): entry '$($entry.id)' has channel '$channel', expected '$ExpectedChannel'. " +
                  "A preview entry must set `"channel`": `"preview`" explicitly, or the engine rejects the whole preview catalog."
        }

        if ($ExpectedChannel -eq 'preview' -and $entry.downloadUrl -match '/releases/latest/download/') {
            throw "$($Path): entry '$($entry.id)' uses the mutable 'latest' URL; previews have no latest alias and must pin an exact release tag."
        }
    }

    return $ids
}

function Test-GamesCatalogFile {
    param(
        [Parameter(Mandatory)] [string]$Path
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "$Path is missing."
    }

    try {
        $parsed = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    }
    catch {
        throw "$Path is not valid JSON."
    }

    $entries = if ($null -eq $parsed) { @() } else { @($parsed) }

    $ids = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($entry in $entries) {
        foreach ($field in @('id', 'name')) {
            if ([string]::IsNullOrWhiteSpace($entry.$field)) {
                throw "$($Path): an entry is missing required field '$field'."
            }
        }

        if ($entry.id -notmatch '^[a-z0-9]([a-z0-9-]*[a-z0-9])?$' -or $entry.id.Length -gt 64) {
            throw "$($Path): id '$($entry.id)' is not a valid kebab-case slug."
        }

        if (-not $ids.Add($entry.id)) {
            throw "$($Path): duplicate id '$($entry.id)'."
        }

        if ($null -eq $entry.reference -or $entry.reference.width -le 0 -or $entry.reference.height -le 0) {
            throw "$($Path): entry '$($entry.id)' needs a reference width/height > 0."
        }

        # The engine reads any other scaleMode as "fit" without complaint, so a typo here would
        # quietly turn a height-scaled game back into a letterboxed one on 16:10 and 4:3 screens.
        $scaleMode = $entry.reference.scaleMode
        if ($null -ne $scaleMode -and $scaleMode -cnotin @('fit', 'height')) {
            throw "$($Path): entry '$($entry.id)' has reference.scaleMode '$scaleMode'; expected 'fit' or 'height'."
        }

        $executables = if ($null -eq $entry.windowMatch.executables) { @() } else { @($entry.windowMatch.executables) }
        $titlePatterns = if ($null -eq $entry.windowMatch.titlePatterns) { @() } else { @($entry.windowMatch.titlePatterns) }
        $hasMatch = ($executables | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) `
            -or ($titlePatterns | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
        if (-not $hasMatch) {
            throw "$($Path): entry '$($entry.id)' needs at least one non-blank windowMatch.executables or windowMatch.titlePatterns entry."
        }
    }

    return $ids
}

function Get-DeclaredPluginNames {
    $pluginNames = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    $sourceFiles = Get-ChildItem -Path 'src' -Filter '*.cs' -Recurse -File
    $pattern = [regex]'public\s+string\s+Name\s*=>\s*"(?<name>[^"]+)"'

    foreach ($file in $sourceFiles) {
        $content = Get-Content -LiteralPath $file.FullName -Raw
        foreach ($match in $pattern.Matches($content)) {
            $name = $match.Groups['name'].Value
            if (-not [string]::IsNullOrWhiteSpace($name)) {
                $pluginNames.Add($name) | Out-Null
            }
        }
    }

    if ($pluginNames.Count -eq 0) {
        throw "No plugin IPlugin.Name declarations were found under src/."
    }

    return $pluginNames
}

$stableIds = Test-CatalogFile -Path 'plugins.json' -ExpectedChannel 'stable'
$previewIds = Test-CatalogFile -Path 'plugins.preview.json' -ExpectedChannel 'preview'
$gameIds = Test-GamesCatalogFile -Path 'games.json'
$declaredPluginNames = Get-DeclaredPluginNames

foreach ($catalogPath in @('plugins.json', 'plugins.preview.json')) {
    $parsed = Get-Content -LiteralPath $catalogPath -Raw | ConvertFrom-Json
    $entries = if ($null -eq $parsed) { @() } else { @($parsed) }

    foreach ($entry in $entries) {
        if (-not $declaredPluginNames.Contains($entry.clientName)) {
            throw "${catalogPath}: entry '$($entry.id)' has clientName '$($entry.clientName)', but no plugin under src/ declares that exact IPlugin.Name."
        }

        # release.yml publishes each plugin as <IPlugin.Name>-win-x64.zip, so an entry's download must be that
        # file. Two plugins share a preview tag short name (SignaturePlugin and SignaturePluginPreview both use
        # `signature`), so a tag alone cannot say which zip a release carries; this catches an entry that
        # points at the other plugin's zip before any user installs it.
        $expectedAsset = "$($entry.clientName)-win-x64.zip"
        $asset = ([uri]$entry.downloadUrl).Segments[-1]
        if ($asset -cne $expectedAsset) {
            throw "${catalogPath}: entry '$($entry.id)' downloads '$asset', but clientName '$($entry.clientName)' is published as '$expectedAsset'."
        }

        if ($null -ne $entry.game -and -not $gameIds.Contains($entry.game)) {
            throw "${catalogPath}: entry '$($entry.id)' names game '$($entry.game)', which does not exist in games.json."
        }
    }
}

$collisions = $previewIds | Where-Object { $stableIds.Contains($_) }
if ($collisions) {
    throw "plugins.preview.json duplicates stable id(s): $($collisions -join ', '). A promoted plugin must be removed from the preview catalog in the same PR."
}

Write-Host "plugins.json ($($stableIds.Count) entries), plugins.preview.json ($($previewIds.Count) entries) and games.json ($($gameIds.Count) entries) are valid."
