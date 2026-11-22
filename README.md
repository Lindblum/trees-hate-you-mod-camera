# Trees Hate You – Camera Modes & 3D

A BepInEx 5 mod for *Trees Hate You* that adds player-controlled camera modes and half side-by-side stereo 3D. Works alongside [Trees Hate You Cheats](https://github.com/Lindblum/trees-hate-you-mod-cheats).

![3rd-person camera](docs/screenshot.jpg)

## Features

- **Camera modes:** tap **R3** (or **F5**) to cycle **Auto → 3rd Person → 1st Person**.
  - **Auto:** the game's own camera.
  - **3rd Person:** orbit the player with the right stick (or hold the right mouse button). The camera pulls in front of walls.
  - **1st Person:** look from the player's eyes. The body faces where you look, so chops and interactions hit what you see. Held axes stay visible.
  - Movement follows the camera. Switching modes blends smoothly, and close-ups and cutscenes still use the game's camera.
  - Depth of field is turned off in the custom modes.
- **3D (half SBS):** toggle in **Settings → Visuals → 3D** or with **F8**. The HUD and menus appear in both eyes.

## Install

1. Download `TreesHateYouCamera-<version>-with-BepInEx.zip` (includes [BepInEx 5.4.23.6 x64](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.6)).
2. Extract it into the game folder, the one with `Trees Hate You.exe`. On Steam: right-click the game → **Manage** → **Browse local files**.
3. Start the game and tap **R3** (or **F5**).

Already have BepInEx 5? Extract the mod-only `TreesHateYouCamera-<version>.zip` instead. To update, extract the new mod-only ZIP over the old one; settings are kept.

## Settings

`BepInEx\config\local.treeshateyou.cameramodes.cfg` (changes apply while the game runs)

| Section | Setting | Default | |
|---|---|---|---|
| Controls | `CycleKey` | F5 | R3 always works too |
| Controls | `YawSpeed` / `PitchSpeed` | 180 / 120 | Right-stick look speed (°/s) |
| Controls | `MouseSensitivity` / `InvertY` | 0.15 / false | |
| General | `DisableDepthOfField` | true | In the custom modes |
| General | `BlendTime` | 1 | Seconds to blend between cameras |
| ThirdPerson | `Distance`, `PivotHeight`, `FieldOfView` | 6, 1.6, 55 | Also `MinPitch` / `MaxPitch` (-30 / 80) |
| FirstPerson | `FieldOfView`, `MaxPitch`, `EyeHeightOffset` | 70, 80, 0 | |
| FirstPerson | `TransitionTime`, `HidePlayerModel`, `FaceView` | 0.6, true, true | |
| Stereo3D | `Mode` / `ToggleKey` | Off / F8 | |
| Stereo3D | `Depth`, `Convergence`, `SwapEyes` | 0.035, 0, false | Convergence 0 = distance to the player |

## Build

Requires the .NET SDK and BepInEx installed in the game. The build copies the DLL into the game's plugins folder; Release builds also put both ZIPs in `dist\` (BepInEx pinned in the `.csproj`, hash-checked, plus `packaging\`).

```
dotnet build -c Release
dotnet build -c Release -p:GamePath="D:\Games\Trees Hate You"   # if the game isn't in the default Steam folder
```

## Uninstall

Delete `BepInEx\plugins\TreesHateYouCamera`. To remove BepInEx too, delete `winhttp.dll`, `doorstop_config.ini`, `.doorstop_version`, `changelog.txt` and the `BepInEx` folder.

## Licenses

The `-with-BepInEx` download includes an unmodified BepInEx and its libraries; their licenses are in `BepInEx\licenses\`.
