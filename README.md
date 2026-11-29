# lil-buddy

**Let another player join your Slime Rancher 2 game from a phone or tablet.** While you play on the PC, they can enjoy flying a drone (equipped with a vac pack and tanks 🎉) around your world or become any slime you've discovered right from the browser on their device. The PC renders the drone's camera and streams it to the phone over your Wi-Fi so you only need a single copy of the game.

<p align="center">
  <img src="docs/images/phone-drone.jpg" alt="On the phone: flying the drone at the ranch with carrots, pink plorts and pogo fruit in the tanks" width="760">
</p>

## What they can do

- **Fly a drone with a working vac.** Feed slimes, go find food, retrieve/sell plorts.
- **Be a slime.** Pick any slime you've found in your game, then hop around, eat food, grow and make plorts.

Up to **two phones** at once. Each player picks a name and colour and is remembered on their device.

| Map | Pick a body | Slime mode |
|---|---|---|
| ![Map](docs/images/phone-map.jpg) | ![Start screen](docs/images/phone-picker.jpg) | ![Slime mode](docs/images/phone-slime.jpg) |

What you see on the PC: their drone with their name over it, and everyone on your compass bar.

![A kid's drone in the game](docs/images/game-drone.jpg)

## Good to know: islands

Slime Rancher 2 only keeps the island **you** are on loaded, so the drones and slimes live there too:

- They can go anywhere on your island (the world loads around them as they fly), but not to another island on
  their own. A teleporter that leads to an island you're not on won't take them there.
- When you travel to another island, they come with you. Their screen shows *Traveling…* while the game loads, and
  they reappear at that island's teleporter (or at the ranch, when you're home).
- If a slime falls into the sea, it comes back the same way: at the ranch or your island's teleporter.

## Requirements

- **Slime Rancher 2** on Windows (Steam). Tested with game version 1.3.0.
- **[MelonLoader](https://melonwiki.xyz/) 0.7.x**, installed into the game and started once (tested with 0.7.3).
- A phone or tablet with a modern browser (Safari, Chrome) on the **same network** as the PC.
- No other mods needed: Starlight isn't required.
- Optional: **[Ranching Together](https://www.nexusmods.com/slimerancher2/mods/118)** for co-op. lil-buddy works with or without it!

## Install

1. Install MelonLoader into Slime Rancher 2 and start the game once, so it can set itself up. Then quit.
2. Download `lil-buddy-0.1.0.zip` (or the newest version) from [Releases](../../releases) or
   [Nexus Mods](https://www.nexusmods.com/slimerancher2/mods/217) and extract it **into the game folder**
   (the folder with `SlimeRancher2.exe`). You should end up with:
   ```
   Slime Rancher 2/
     Mods/LilBuddy.dll
     UserData/LilBuddy/LilBuddy.Core.dll
     UserData/LilBuddy/map.jpg, map.json, fog.json, fog/…
   ```
3. Start the game. If Windows asks whether Slime Rancher 2 may use the network, allow it on **private networks**.
4. Find your PC's local IP address (open a command prompt and run `ipconfig`; look for `IPv4 Address`, e.g.
   `192.168.1.20`).
5. On the phone, open the browser and go to `http://<that address>:8787`, for example `http://192.168.1.20:8787`.
6. Pick a name, a colour and drone or slime, then press play.

> **Tip:** on iPhone/iPad, use **Share → Add to Home Screen** for full screen. The page always shows in landscape.

## Co-op with Ranching Together

Install lil-buddy on **both** PCs. On the second PC, edit `UserData/LilBuddy/config.json`:

```json
{ "role": "remote", "hostAddr": "HOST-PC-NAME-OR-IP" }
```

The phones always connect to the **host** PC. The second player sees the drones, their names and pings too.

## Settings

`UserData/LilBuddy/config.json` is created with the defaults on first run and re-read while the game runs. The ones
you might want to change:

| Setting | Default | What it does |
|---|---|---|
| `maxDrones` | `2` | How many phones can fly at once (max 2) |
| `fps` / `fpsShared` | `30` / `22` | Stream frame rate, alone / with two phones |
| `width`, `height` | `720`, `324` | Stream resolution |
| `quality` | `55` | JPEG quality of the stream |
| `abr` | `true` | Lower quality/resolution automatically when the Wi-Fi struggles |
| `speed`, `climb`, `turnRate` | `7`, `3.5`, `90` | Drone handling |
| `leash` | `0` (off) | Pull a drone back if it gets this many metres from your character |
| `maxHeight` | `0` (off) | Don't let a drone fly more than this many metres above your character |
| `role`, `hostAddr` | `host`, empty | Co-op, see above |
| `forceGamepad`, `padGuard` | `false` | Handheld PCs (Steam Deck, ROG Ally): keep the game on the built-in controller |

## Troubleshooting

- **The phone can't connect.** Check the phone is on the same Wi-Fi as the PC (not mobile data or a guest network),
  that you used the PC's IPv4 address with `:8787`, and that Windows Firewall allows Slime Rancher 2 on private
  networks.
- **The picture stutters.** Move closer to the router, or lower `fps`, `width`/`height` or `quality`. With two phones,
  each stream costs some game FPS.
- **Something else.** Look in `MelonLoader/Latest.log` for lines starting with `[lil-buddy]`.
- **Upgrading from an early build** that used `Mods/DroneCamLoader.dll` and `UserData/DroneCam`: delete
  `Mods/DroneCamLoader.dll`. Your settings folder is moved to `UserData/LilBuddy` automatically on the next start.

## Building from source

You need the [.NET SDK](https://dotnet.microsoft.com/download) (6.0 or newer) and the game with MelonLoader installed
(it generates the assemblies the build references).

```bat
build.cmd "C:\Program Files (x86)\Steam\steamapps\common\Slime Rancher 2"
package.cmd "C:\Program Files (x86)\Steam\steamapps\common\Slime Rancher 2"
```

`build.cmd` builds the loader (`src/Loader`) and the mod itself (`src/Core`). `package.cmd` builds and puts the release
zip in `dist/`. The loader reloads `LilBuddy.Core.dll` whenever the file changes, so you can rebuild and copy it in
while the game is running.

## Publishing a release

1. Bump `VER` in `package.cmd` (and the version strings in `src/Core/DroneCam.cs` and `src/Loader/Loader.cs`), then run
   `package.cmd "<game folder>"`.
2. Create a GitHub release (tag `vX.Y.Z`), attach `dist/lil-buddy-X.Y.Z.zip`, write the notes and publish.
3. The **Publish to Nexus Mods** workflow uploads that zip to Nexus as a new version, with the release notes as the
   changelog. It stays off until it's set up once:
   - the [Nexus page](https://www.nexusmods.com/slimerancher2/mods/217) and its first file already exist;
   - repo secret `NEXUSMODS_API_KEY` (from [Nexus API keys](https://www.nexusmods.com/settings/api-keys)) and repo
     variables `NEXUSMODS_FILE_ID` / `NEXUSMODS_MOD_ID` are set (the v3 API IDs of that file and mod).

## Credits

- Built on [MelonLoader](https://github.com/LavaGang/MelonLoader), [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop)
  and [Harmony](https://github.com/pardeike/Harmony).
- Works alongside [Ranching Together](https://www.nexusmods.com/slimerancher2/mods/118), which isn't included here.
- The map image and fog overlays in `assets/map` come from Slime Rancher 2's own map.
- Not affiliated with or endorsed by Monomi Park. Slime Rancher is a trademark of Monomi Park.

## License

[MIT](LICENSE)
