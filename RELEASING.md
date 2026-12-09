# Releasing plugins

`SignaturePlugin` and `ItemTrackerPlugin` are the releasable plugins. Each is released on its own, on
the stable and the preview channel, with its own version line: one release ships one plugin, and its
tag names that plugin (see "One version line per plugin" below).
`MissionPlugin` and `RefineryPlugin` remain under `src/` as frozen proofs of concept: they are
outside `OcrxPlugins.slnx`, nothing builds or tests them, and `$AllowedPlugins` in
`scripts/ReleaseDescriptor.Validate.ps1` rejects any descriptor that selects one. Reviving either
means restoring its test project from git history and adding it back to the solution, the allowlist
and CI in the same PR.

## Prepare and publish a release

1. Add `.github/release-manifests/<tag>.json` in the release PR, selecting exactly one plugin. Every tag
   names that plugin by its short name (`signature`, `itemtracker`): stable tags are
   `v<major>.<minor>.<patch>-<short>`, as in `v2.10.2-signature` or `v1.0.0-itemtracker`; preview tags
   add the stage, as in `v1.2.4-signature-alpha.1`, `v1.2.4-signature-beta.2` or
   `v1.1.0-itemtracker-alpha.1`.
   A stable descriptor must list its `changes`, one user-facing `Kind: text` line per change; they become
   the release's `CHANGELOG.md` asset, which the engine shows before and after an update. See
   `.github/release-manifests/README.md`.
2. Merge the PR into `master`. The merge itself is what ships the release: the Release workflow
   triggers on the push to `master`, resolves the tag from whichever descriptor the merge added,
   validates it, builds and publishes the selected plugin(s), and creates the GitHub release —
   `gh release create` cuts the tag on the merge commit as part of creating the release, so there is
   no separate tagging step and nothing to push by hand. Editing an existing descriptor releases it
   too, unless its tag already exists as a release: then the workflow finds the release and skips, so
   a typo fix on a descriptor that has shipped changes nothing. A descriptor whose tag has not shipped
   yet (for instance an edit made after a failed release run) is released by that push.
   Nothing else releases: a PR that touches `src/` but adds no descriptor merges without publishing
   anything, and its changes go out with the next descriptor. CI says so with a notice on the PR.
3. Pick the tag so CI accepts it. On a stable descriptor, CI requires the tag to be strictly greater
   than the latest stable release **of the same plugin** (`gh release list --exclude-pre-releases`,
   filtered by `Get-LatestStableTag -Plugin`) and the bump to cover `changes`: any `Added` entry needs
   at least a minor bump (`v2.7.2` to `v2.8.0-signature`); `Changed`, `Fixed` and `Removed` need at
   least a patch bump (`v2.7.3-signature`). A larger bump is always allowed, and a plugin's first
   stable release may start at any version. Previews are not compared with the stable line.
4. After a successful **stable** release, open the catalog PR: point the plugin's `plugins.json`
   entry at the new release,
   `https://github.com/PetitCastor/ocrx-plugins/releases/download/<tag>/<Plugin>-win-x64.zip`. Users
   are offered the update only once that PR merges, so it is part of every stable release. CI (the
   "Catalog download URL format gate") requires each `plugins.json` entry to pin a stable tag of its own
   plugin that has already been released, so the catalog PR cannot merge before the release exists.
   Preview releases belong in `plugins.preview.json` only after an engine version that supports the
   opt-in preview catalog has shipped.
5. Every `plugins.preview.json` entry must set `"channel": "preview"` explicitly, and its
   `downloadUrl` must pin the exact release tag, as stable entries do. An entry
   missing `channel` (or carrying the wrong value) is not merely dropped: the engine's
   `PluginCatalog.TryParse` rejects the entire preview catalog for every user, so no preview shows
   up at all. Promoting a plugin to stable must remove its id from `plugins.preview.json` in the
   same PR that adds it to `plugins.json` — an id present in both is also rejected outright.
   `scripts/Test-PluginCatalog.ps1` (run in CI on every PR) enforces all of this before merge.

## One version line per plugin

Plugins are independent: releasing one never gives another a new version, and each has its own
version line, changelog and update link.

- **Tags.** One repository holds every plugin's releases, so each tag carries its plugin's short name.
  `v1.0.0` to `v1.0.16` and `v2.x.y` are taken by SignaturePlugin's history, from before the rule; those
  plain tags still count as SignaturePlugin's stable line (`$LegacyStablePlugin` in
  `scripts/ReleaseDescriptor.Validate.ps1`), and no new release may use a plain tag.
- **No `releases/latest`.** GitHub keeps one "latest" release for the whole repository, so a link
  through it can only ever serve one plugin: a stable `ItemTrackerPlugin` release becoming "latest"
  would have made `releases/latest/download/SignaturePlugin-win-x64.zip` a 404, for updates and for new
  installs alike. The Release workflow creates every release with `--latest=false`, and each
  `plugins.json` entry pins its own plugin's release instead. The engine reads the version straight
  out of that pinned link and offers an update whenever it differs from the installed one, which every
  shipped engine already does.
- **Changelog.** A stable release's `CHANGELOG.md` builds on the previous stable release of the same
  plugin only.

## Preview testers

Preview builds are public GitHub prereleases, unsigned, opt-in, and may change incompatibly. Testers
download the exact release asset from the GitHub prerelease page and should report the full release
tag, the engine version from the release notes ("Tested against OCRX engine ..."), and reproduction details. Plugin previews are executable
release assets; they do not require prerelease NuGet SDK packages.
