# Family Time Online

Online multiplayer mod for **Family Time Ep. 4** (build 130, Windows).
Works like Luna Multiplayer for KSP: players connect to a central **hub**, one player in a room
simulates the world and the others mirror it.

*Deutsch: siehe `LIESMICH.txt` im Download.*

This repository contains the full source code so the mod can be reviewed.
It does **not** contain any files from the game itself.

| | |
|---|---|
| Mod version in this source | **0.7.8** (protocol 7) |
| Current release | 0.7.8 |
| Loader | [Unity Doorstop](https://github.com/NeighTools/UnityDoorstop) (`winhttp.dll`), no BepInEx |
| Language | C# |

## Structure

All files are in one folder:

- `Server.cs`: the hub (FamilyTimeServer.exe), runs on Windows or on Linux with Mono
- `Protocol.cs`: network protocol, used by the mod and the hub
- all other `.cs` files: the mod (FamilyTimeOnline.dll), loaded into the game by Doorstop
- `build.sh`: builds both

Entry point of the mod: `Loader.cs` (`Doorstop.Entrypoint.Start()`).

## What the mod does on your PC

Everything the mod touches, so reviewers don't have to search for it:

**Network**
- Connects only to the hubs listed in `hub.txt` or added by the player in the menu (TCP, default port 7777).
- Sends: player name, position, animation state, world changes, chat, and the world save when you host.
- Receives: the same from other players, plus the world save when you join a room.

**Files it writes**
- Its own folder: `einstellungen.cfg` (settings and saved hubs), `log.txt`, and `benchmark.csv` only when the pup benchmark is run.
- The game's save folder: the online world as its own saves (`online_welt` and `online_sync`). Your own saves are not touched.
- `doorstop_config.ini`, a new `FamilyTimeOnline_<version>.dll` and its readme files, **only** when the player uses the alpha download (see below).

**Programs it starts**
- `FamilyTimeServer.exe` from its own folder, only when the player clicks "Start server on this PC".

**Links**
- Opens a donation link in the browser only when the player clicks the button. Only `https://` links are accepted.

**Alpha download** (`AlphaUpdate.cs`)
- A hub can offer a newer mod version for testers. It is protected by a password set by the hub owner.
- The player has to enter the password and click to download. Nothing is installed automatically.
- The new DLL is saved next to the old one and loaded at the next game start.
- ⚠️ This means the downloaded code runs on the player's PC. Only use the alpha download on a hub you trust.

## What the hub does

- Keeps rooms, world saves with history (`verlauf/`), joins, bans and settings in its folder.
- Serves the alpha files from its `alpha/` folder, only with the correct password. Locks out after 5 wrong tries in 10 minutes.
- Config: `server.cfg` (see the comments inside). Keep the real file private, it can contain your alpha password.

## Building

You need your own copy of the game, because the mod is compiled against its libraries.

```
GAME_DIR="/path/to/Family Time" ./build.sh
```

Requirements: .NET SDK (for the C# compiler `csc.dll`) and Mono (`mcs`) for the hub.
The mod build is deterministic, so the same source gives the same DLL.

On Windows you can run the same commands from Git Bash or WSL, or call `csc.dll` from your .NET SDK with the arguments in `build.sh`.

## Installing (players)

1. Unzip the release into the game folder (next to `FamilyTime.exe`).
2. Start the game and open the online menu.

Details: `README_EN.txt` in the download.

## Hosting a hub (Linux VPS)

See `HUB_ANLEITUNG.txt` and `install_hub.sh` in the hub download.

## Credits

- Family Time by sgthale. This is an unofficial fan mod.
- Unity Doorstop by NeighTools (MIT). Not included in this repository.
