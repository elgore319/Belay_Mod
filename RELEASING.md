# Releasing Crew

Crew was called Not Alone, then Tethered, and before that Belay. Files, folders, the GUID and the `Belay.dll` asset keep the old name on purpose (see below).

1. **Bump the version in a PR.**
   - Set the version in `src/Belay/Belay.csproj` (`<Version>`) and `src/Belay/Plugin.cs` (`Version`).
   - Build it, then copy `src/Belay/bin/Release/Belay.dll` to `release/Belay.dll`.
   - Write `last_release_notes.md`.
   - Merge the PR to main.
2. **Run the release workflow.** On GitHub, open Actions > **Release** > **Run workflow** on main, and enter `tag = vX.Y.Z`. You can also tick or untick pre-release. The workflow creates the tag and the release itself. Pushing a `vX.Y.Z` tag works too.
3. **Wait about a minute.** The workflow checks that the tag, `Belay.csproj`, `Plugin.cs` and `release/Belay.dll` all agree, and fails on purpose if they don't. It then builds `Crew-X.Y.Z-installer.zip` (with BepInEx) and `Crew-X.Y.Z-mod-only.zip` with `installer/make-package.sh`, and publishes them with `last_release_notes.md` as the release text.

Players' games update themselves. Belay.dll carries a small BepInEx patcher (`src/BelayUpdater`, built automatically with Belay) and installs it to `BepInEx\patchers\Belay`. On every launch that patcher reads this repo's releases (the repo must be public) and replaces `Belay.dll` with the newest release's `Belay.dll` asset before Belay loads, so one start is enough. While the game runs, Belay also rechecks every 10 minutes and offers a restart when a new release is downloaded. Keep the asset name `Belay.dll` (older installs only look for that name, so it must not follow the rename), and always bump the version, because the updater only installs versions that are higher than the one running.

Rules:
- Never run the release before the version bump is merged, or the release will report the old version.
- A tag can't be reused. If a release goes wrong, move to the next version number.
- `release/Belay.dll` is committed because GitHub's runners can't compile Belay: it builds against the game's DLLs, which must never be committed.

## Dev tools are not in releases

The dev menu, test bots and the local test client live in a separate plugin, `src/CrewDevTools` (see its README). `release/Belay.dll` is built from `src/Belay` alone, so releases never include them. Don't add the dev pack to `installer/make-package.sh` or the Release workflow.
