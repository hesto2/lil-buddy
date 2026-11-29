# Nexus Mods page

Everything for the lil-buddy page on Nexus Mods (Slime Rancher 2). Creating the page and its first file has to be done on
the website; after that, publishing a GitHub release uploads new versions automatically (`.github/workflows/nexus.yml`).

## Add mod: fields

| Field | Value |
|---|---|
| Game | Slime Rancher 2 |
| Mod name | lil-buddy |
| Summary (max 255) | Let another player join your game from a phone or tablet browser: fly a vac drone with tanks or be any slime you've discovered, streamed from your PC over Wi-Fi. One copy of the game, nothing to install on the phone. |
| Category | Gameplay (or Miscellaneous if Gameplay isn't offered) |
| Version | 0.1.0 |
| Author | hesto2 |
| Language | English |
| Description | paste `description.bbcode` |
| Primary image | `docs/images/phone-drone.jpg` |
| More images | `phone-map.jpg`, `phone-picker.jpg`, `phone-slime.jpg`, `game-drone.jpg` |
| Requirements | Off-site: MelonLoader 0.7.3 — https://melonwiki.xyz/. Nexus: Ranching Together (optional, for co-op) |
| Tags | Gameplay, English, Quality of Life, Utilities for Players, AI-Generated Content, AI Media |
| Source code | https://github.com/hesto2/lil-buddy |

## Files tab: first file

| Field | Value |
|---|---|
| File | `lil-buddy-0.1.0.zip` from https://github.com/hesto2/lil-buddy/releases/tag/v0.1.0 |
| File name | lil-buddy |
| Version | 0.1.0 |
| Category | Main files |
| Description | Extract into the Slime Rancher 2 folder (needs MelonLoader). Setup guide on the description tab. |

## Then, for automatic uploads

1. Files tab → tick **Advanced** → note the **mod ID** and the **file ID**.
2. `gh variable set NEXUSMODS_MOD_ID -R hesto2/lil-buddy -b <mod id>` and `gh variable set NEXUSMODS_FILE_ID -R hesto2/lil-buddy -b <file id>`
3. `gh secret set NEXUSMODS_API_KEY -R hesto2/lil-buddy` (paste the key from https://www.nexusmods.com/settings/api-keys)
