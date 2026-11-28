# lil-buddy

**Let your kids join your Slime Rancher 2 game from a phone or tablet.** While you play on the PC, they fly a little
vac drone around your world (or become any slime you've discovered) right from the browser on their device. No app to
install, no second copy of the game: the PC renders the drone's camera and streams it to the phone over your Wi-Fi.

<p align="center">
  <img src="docs/images/phone-drone.jpg" alt="On the phone: flying the drone at the ranch, with both players' names showing" width="760">
</p>

## What they can do

- **Fly a drone with a working vac.** Suck up food, plorts and slimes, shoot them back out, and see what's in the tanks.
- **Be a slime.** Pick any slime you've found in your game, then hop around, eat food, grow and make plorts.
- **Use the map.** It's the game's own map with everyone on it; tap a player to fly to them.
- **Ping spots.** Middle-click in the game and an arrow shows up on their screen (and on your compass); they have a
  ping button too.
- **Travel with you.** Drones use teleporters like a player, and slimes that fall into the sea come back at the ranch.
- **Show up in your game.** You see their drone with their name over it and on your compass bar, and they see your
  character.

Up to **two phones** at once. Each kid picks a name and colour and is remembered on their device.

| Map | Pick a body | Slime mode |
|---|---|---|
| ![Map](docs/images/phone-map.jpg) | ![Start screen](docs/images/phone-picker.jpg) | ![Slime mode](docs/images/phone-slime.jpg) |

What you see on the PC: their drone with their name over it, and everyone on your compass bar.

![A kid's drone in the game](docs/images/game-drone.jpg)

## Requirements

- **Slime Rancher 2** on Windows (Steam).
- **[MelonLoader](https://melonwiki.xyz/) 0.7.x**, installed into the game and started once (tested with 0.7.3).
- A phone or tablet with a modern browser (Safari, Chrome) on the **same network** as the PC.
- Optional: **[Ranching Together](https://www.nexusmods.com/slimerancher2)** for co-op. lil-buddy works without it.

## Install

1. Install MelonLoader into Slime Rancher 2 and start the game once, so it can set itself up. Then quit.
2. Download `lil-buddy-0.1.0.zip` (or the newest version) from [Releases](../../releases) and extract it **into the game folder**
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

## Phone controls

| Control | What it does |
|---|---|
| Touch and drag on the left side | Joystick: up/down moves forward/back, left/right turns |
| ▲ / ▼ (right) | Fly up / down. As a slime, ▲ jumps (flying slimes fly) |
| Vac button | Hold to suck things up. You can also tap something on screen to pull it in |
| Shoot button | Shoot out what's in the selected tank (tap a tank at the top to pick it) |
| Action button (slimes) | The slime's special move |
| Map button | Open the map; tap a player to fly to them, or the slime button to change body |
| Ping button | Mark the spot in the middle of the screen for everyone |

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
| `leash` | `35` | How far a drone may fly from your character (metres) |
| `maxHeight` | `25` | How high above the ground a drone may fly (metres) |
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

## Credits

- Built on [MelonLoader](https://github.com/LavaGang/MelonLoader), [Il2CppInterop](https://github.com/BepInEx/Il2CppInterop)
  and [Harmony](https://github.com/pardeike/Harmony).
- Works alongside [Ranching Together](https://www.nexusmods.com/slimerancher2), which isn't included here.
- The map image and fog overlays in `assets/map` come from Slime Rancher 2's own map.
- Not affiliated with or endorsed by Monomi Park. Slime Rancher is a trademark of Monomi Park.

## License

[MIT](LICENSE)
