# Crew Dev Tools (dev pack)

Team-only add-on for Crew. Releases don't include it: the Release workflow ships `release/Crew.dll` alone, and that DLL has no dev tools in it.

What it adds:

- The dev menu, **Ctrl + Shift + F9**: Teleport (god mode, fly, teleport), Tilesets, Bots.
- Test bots (Bots page) and the bot POV window (F8).
- The placement editor (Place page): load a terminal room, pick up its vote terminal or biochamber with G, set it down with G and lock it with L. Locked spots are saved to `BepInEx/config/Crew.placements`. Copy that file's lines into `src/Crew/World/Placements.txt` to ship them in Crew.
- The local test client: a second copy of the game on the same PC that joins your game without Steam (Bots page > "Open test client window"; F9 in that window toggles autopilot).

## Build

Build it from the same commit as the Crew DLL it runs with, since it uses Crew's internals:

```
cd src/CrewDevTools
dotnet build -c Release            # or -p:GameDir=... / -p:DeployToGame=true
```

This builds Crew too. Output: `src/CrewDevTools/bin/Release/CrewDevTools.dll`.

## Install

Easiest: run `devpack/Install Crew Dev Tools.bat` (it finds the game and copies the prebuilt `devpack/CrewDevTools.dll`). Then tick **Dev menu** at the bottom left of the main menu; Ctrl + Shift + F9 does nothing until it's ticked (setting `[Dev Menu] Enabled`).

By hand: copy `CrewDevTools.dll` to `BepInEx\plugins\CrewDevTools\CrewDevTools.dll`, next to Crew (`BepInEx\plugins\Crew\Crew.dll`). Delete it to go back to the plain release. Its settings live in `BepInEx\config\brasswhuckle.crew.devtools.cfg`.

When you change the dev pack or bump Crew, rebuild it and copy the DLL to `devpack/CrewDevTools.dll`. The auto-updater only updates Crew. After Crew updates, rebuild the dev pack from that release's commit; it logs a warning when the Crew version it was built for doesn't match.

## How it plugs in

- `Net/DevHooks.cs` (in Crew): menu-open flag and bot hurt/knock/bring-along hooks. Empty without the pack.
- `Net/TestLink.cs` (in Crew): inert test client link; the pack swaps in `LoopbackLink` with `NetSession.UseTestLink`.
- Local bots still register through `NetSession.AddLocalBot`, so Crew's systems treat them as teammates.
- A copy started with `-crew-testclient` never self-updates, even without the pack.
