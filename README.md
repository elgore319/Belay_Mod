# Crew, a co-op mod for White Knuckle

_**Crew** is a co-op mod for White Knuckle. It is unofficial and not made or endorsed by Dark Machine Games or DreadXP._

Seamless co-op for **White Knuckle**: up to 8 climbers in one superstructure, roped together.

Built on BepInEx 5 + Harmony, using Steam lobbies and Steam P2P (the game already ships Facepunch.Steamworks).

## What works in 0.5.0

- **Steam lobbies**: host as Public, Friends-only or Private (up to 8). Browse public Crew lobbies in-game, or join friends through Steam invites / "Join game".
- **Same superstructure for everyone**: the lobby carries a world seed, fed into White Knuckle's level generator at the start of every run.
- **Run flow**: the host picks a gamemode from the normal menu and everyone in the lobby is pulled into the same run (same gamemode options, same fresh seed). Only the host can start runs; in a lobby "Continue" starts a new shared run instead of a save. When the host restarts, everyone gets a new superstructure.
- **Late join**: joining a lobby mid-run loads you straight into it, and if you spawn far below the host you're carried up level by level and placed next to them.
- **One death goo**: the host's goo is the real one and rises for everyone. It chases the lowest living climber, not the host, and still kills each player who falls into it.
- **Shared doors**: when someone opens a door, it opens for everyone. When the first player goes through a door that shuts behind them, everyone sees "DOOR CLOSING IN 15" and it shuts for all players at once. The host sets the countdown (10-20 s).
- **Death and revives**: dying in a lobby doesn't end your run. You spectate your teammates (Tab switches who you watch). A living teammate brings you back at a terminal (paying the revive cost in roaches from **their own wallet**, default 4; host sets 0-50) or by using a totem they're holding (free, the totem is used up). Money is never shared. When everyone is dead, the team comes back from its disk save if it has one; otherwise the run ends.
- **Totems**: a co-op revive item. Half of the save disks a level puts down are totems instead (the same ones on every PC), and vending machines and the shopkeeper sell them (4 roaches). Using a totem you're holding revives a dead teammate right where you are, for free.
- **Disks and save terminals in co-op**: disks work as in the base game. Insert them at a save terminal and reformat them into a disk save, which belongs to the whole team. It's only used when everyone is dead (when the team would have had its game over), and then the whole team comes back from it together, so nobody respawns alone behind the mass. It can't be loaded by hand in co-op. Solo play is unchanged.
- **Crew menu**: a CREW entry in the main menu and pause menu opens a full-screen page: Lobby, Players (rope order, flags players running different mods than the host), Rules (host sets rope, door timer, revive cost), Mods and Settings (rebind keys).
- **Mod manager**: the Mods tab lists every installed BepInEx mod with an on/off switch. Mods can't be unloaded while the game runs, so a switch applies the next time you start the game (the menu says so and has a Quit button). It works by renaming the mod's DLL to `.dll.disabled` and back.
- **Teammates in the world**: each player shows up as a colored body with two hands and a name tag. Hands turn white while gripping.
- **The rope**: players are roped in a chain in join order (1-2, 2-3, ...). Past the rope length you get reeled back toward your partner, and if your partner is gripping a wall, your fall is caught (no fall damage). The host sets rope length and can turn it off.

Not synced yet: enemies, items, pitons, or crank-operated doors. See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the plan.

## Playing

1. Install BepInEx 5 (x64) into the game folder if it isn't there yet.
2. Put `Crew.dll` in `BepInEx\plugins\Crew\`.
3. Start the game and pick **CREW** in the main menu.
4. Host a lobby (or join one). The host picks a gamemode from the main menu and everyone follows automatically.

If another White Knuckle multiplayer mod is installed, switch it off in the Crew menu's Mods tab and restart the game.

## Building

Requires the .NET SDK (6 or newer) and a White Knuckle install with BepInEx.

```
dotnet build src/Crew -c Release -p:DeployToGame=true
```

The build finds the game by itself in the usual Steam folders (`C:\Program Files (x86)\Steam`, or a `SteamLibrary` on drives C to F). If yours is elsewhere, either pass `-p:GameDir="<path to White Knuckle>"`, set a `WHITE_KNUCKLE_DIR` environment variable, or create `src/GameDir.props.user` (git-ignored):

```xml
<Project><PropertyGroup><GameDir>E:\Games\White Knuckle</GameDir></PropertyGroup></Project>
```

Without an install, copy the game DLLs into `lib/` at the repo root (`lib/White Knuckle_Data/Managed/*.dll` and `lib/BepInEx/core/*.dll`). With `DeployToGame=true` the DLL is copied into `BepInEx\plugins\Crew` after each build. Game DLLs are never committed.

## Config

`BepInEx\config\brasswhuckle.crew.cfg`: menu key, default rope length, rope visibility, network send rate.

## Made with AI

Crew's code, models and packaging were written with the help of Claude, an AI model by Anthropic. The team designed, directed and playtested everything. The DLLs say so in their `AI_Assisted_Creation` and `AI_Model_Vendor` assembly metadata.

## Downloads and license

Releases: https://github.com/BrassWhuckle/Crew/releases (download page: https://tinkerwithwandsanywhere.com).

Crew is open source under the MIT license (see [LICENSE.txt](LICENSE.txt)), copyright BrassWhuckle. The installer bundles BepInEx, which keeps its own licenses ([THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)).
