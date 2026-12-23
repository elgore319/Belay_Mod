# Releasing Crew

1. **Bump the version in a PR.**
   - Set the version in `src/Crew/Crew.csproj` (`<Version>`) and `src/Crew/Plugin.cs` (`Version`).
   - Build it, then copy `src/Crew/bin/Release/Crew.dll` to `release/Crew.dll`.
   - Write `last_release_notes.md`.
   - Merge the PR to main.
2. **Run the release workflow.** On GitHub, open Actions > **Release** > **Run workflow** on main, and enter `tag = vX.Y.Z`. You can also tick or untick pre-release. The workflow creates the tag and the release itself. Pushing a `vX.Y.Z` tag works too.
3. **Wait about a minute.** The workflow checks that the tag, `Crew.csproj`, `Plugin.cs` and `release/Crew.dll` all agree, and fails on purpose if they don't. It then builds `Crew-X.Y.Z-installer.zip` (with BepInEx) and `Crew-X.Y.Z-mod-only.zip` with `installer/make-package.sh`, and publishes them with `last_release_notes.md` as the release text.

**Where releases go.** Public releases live in the team repo, [BrassWhuckle/Crew](https://github.com/BrassWhuckle/Crew). The workflow copies the source there as one commit (no history; `.github/`, `release/` and `last_release_notes.md` stay here), publishes the release there, then publishes it here too. It signs in as the team's GitHub App using the `ORG_APP_ID` and `ORG_APP_PRIVATE_KEY` secrets of this repo. Before publishing anything it fails if a personal name shows up in the copied files, the release notes or `release/Crew.dll`, or if one of the mod's earlier names shows up outside `src/Crew/Migration.cs`.

**Moving old installs.** Builds from before the move update from this repo and only download the old DLL name, so the release here also carries `Crew.dll` under that name. When it loads, `src/Crew/Migration.cs` copies it to `BepInEx\plugins\Crew\Crew.dll`, carries the settings over and removes the old files. Keep doing this until this repo goes private; after that, Migration.cs can be deleted.

Players' games update themselves. Crew.dll carries a small BepInEx patcher (`src/CrewUpdater`, built automatically with Crew) and installs it to `BepInEx\patchers\Crew`. On every launch that patcher reads the releases of `Plugin.DefaultUpdateRepo` (BrassWhuckle/Crew, which must be public) and replaces `Crew.dll` with the newest release's `Crew.dll` asset before Crew loads, so one start is enough. While the game runs, Crew also rechecks every 10 minutes and offers a restart when a new release is downloaded. Keep the asset name `Crew.dll` (installed copies only look for that name), and always bump the version, because the updater only installs versions that are higher than the one running.

Rules:
- Never run the release before the version bump is merged, or the release will report the old version.
- A tag can't be reused. If a release goes wrong, move to the next version number.
- `release/Crew.dll` is committed because GitHub's runners can't compile Crew: it builds against the game's DLLs, which must never be committed.

## Dev tools are not in releases

The dev menu, test bots and the local test client live in a separate plugin, `src/CrewDevTools` (see its README). `release/Crew.dll` is built from `src/Crew` alone, so releases never include them. Don't add the dev pack to `installer/make-package.sh` or the Release workflow.

## Thunderstore and Nexus Mods

Mod sites get a separate build with no self-updater, because both sites forbid mods that download updates themselves. Mod managers (Thunderstore) or the player (Nexus) update it instead. The version mismatch notice still shows in lobbies.

1. Build it from the same commit as `release/Crew.dll`: `dotnet build src/Crew -c Release -p:ModSite=true`. The output goes to `src/Crew/bin/Release-ModSite/Crew.dll`, so it never mixes with the normal build.
2. Run `installer/make-mod-site-packages.sh X.Y.Z src/Crew/bin/Release-ModSite/Crew.dll dist-sites`. It refuses a DLL that still has the updater, and makes `Crew-X.Y.Z-thunderstore.zip`, `Crew-X.Y.Z-nexus-installer.zip` and `Crew-X.Y.Z-nexus-mod-only.zip`.
3. Upload by hand: the Thunderstore zip to the team's Thunderstore page, the Nexus zips with `installer/mod-sites/NEXUS.md` as the upload sheet. Package text lives in `installer/mod-sites/` (`OVERVIEW.md` is the shared description).

Keep `BepInEx-BepInExPack` in `installer/mod-sites/thunderstore/manifest.json` at the version listed on the White Knuckle Thunderstore page.

