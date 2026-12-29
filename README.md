# zwroe CFG

A free keyboard and mouse remapper for Apex Legends on Windows through Steam.

[**Download**](https://github.com/zwroe/zwroeCFG/releases/latest) • [**Installation guide**](#installation-guide) • [**GitHub**](https://github.com/zwroe/zwroeCFG) • [**zwroe.site**](https://zwroe.site) • [**Discord**](https://discord.gg/KMS8uFhqwV) • [**Ko-fi**](https://ko-fi.com/zwroe)

![Tour of the four zwroeCFG tabs showing how to rebind a key, verify setup and copy a report](docs/zwroeCFG.gif)

## Installation guide

> **Account risk** — EA prohibits macros that send multiple movement inputs from one keypress. Review [EA's guidance on tap-strafe macros](https://forums.ea.com/discussions/apex-legends-general-discussion-en/tap-strafe-macro/5572624/replies/5572626) before using automated inputs.

### 1. Install and open zwroeCFG

1. Close Apex and any other controller remappers, including DS4Windows.
2. Install the [**.NET 8 Desktop Runtime** for Windows](https://dotnet.microsoft.com/en-us/download/dotnet/8.0). Choose **x64** on a 64-bit Intel or AMD PC.
3. Run the installer from [**ViGEmBus releases**](https://github.com/nefarius/ViGEmBus/releases/latest). Restart Windows if prompted. This driver lets zwroeCFG create a virtual Xbox 360 controller.
4. On the [latest zwroeCFG release](https://github.com/zwroe/zwroeCFG/releases/latest), open **Assets** and download **`zwroe.zip`**. GitHub's **Source code** archives are for developers.
5. Right-click **`zwroe.zip`** → **Extract All**. Open the extracted folder and run **`zwroe.exe`**. Keep all six files together. If you are updating, close the old app first and extract into a fresh folder. Your saved profile stays in `%APPDATA%\Rebind`.

### 2. Apply the Steam controller layout

1. Leave zwroeCFG running. Sign in to the Steam account you use for Apex.
2. In **Library**, right-click **Apex Legends** → **Properties** → **Controller** and select **Enable Steam Input**.
3. Open the [**zwroe Steam layout**](https://f7v3.short.gy/BPHHWR) in Steam. Select the virtual Xbox 360 controller if prompted, then choose **Apply Layout**.
4. Close the layout screen and reopen **Controller Layout** for Apex. Confirm the selection stuck and the left stick uses `I`, `J`, `K`, `L`. Opening the preview alone does not save the layout.

### 3. Set the Apex keybinds

Launch Apex through Steam. **Insert** toggles remapping. Pause it while editing **Settings → Mouse/Keyboard**. Use a second bind slot where available to keep your usual keys.

| Apex action | Bind in Apex |
| --- | --- |
| Move forward | `I` |
| Move backward | `K` |
| Move left | `J` |
| Move right | `L` |
| Jump | `Y` |
| Interact / Pickup | `E` |
| Inspect weapon | `N` |
| Crouch (Hold) | `Left Ctrl` |

With the default profile you still press **W/A/S/D** and **Space**. The table shows the keys Apex receives. Save the binds, exit Apex so it writes the settings to disk, and press **Insert** again to turn remapping back on.

### 4. Verify setup

In zwroeCFG, click **Save config** and open **System → Verify setup**.

| Result | What to do |
| --- | --- |
| **Pass** | The local check passed. |
| **Fix** | Follow the instruction in that row. Restart zwroeCFG after installing or repairing ViGEmBus. |
| **Check** | Confirm the setting manually. For **Last Steam load**, launch Apex through Steam with zwroeCFG open, then recheck. |

After changing Steam or Apex settings, click **Run again**. If you still need help, choose **Copy report**, review it and paste it into [Discord](https://discord.gg/KMS8uFhqwV). The report excludes account IDs, paths and raw logs. Nothing is uploaded automatically.

## Features

Choose **Movement** for direction keys, jump and tap strafe, **Techniques** for mantle jump and superglide, **Utilities** for fast loot and inspect, or **System** for the toggle shortcut and diagnostics. Click a keycap and press the new key or mouse button. Press Esc to cancel.

- **Verify setup** checks the virtual controller connection, input hooks, saved profile, Steam's Xbox 360 layout for Apex, last recorded controller load and saved Apex binds. It cannot confirm what Apex received during play.
- **Tap strafe** sends keyboard directions alongside the virtual stick by default.
- **Keyboard only** under **Movement → Tap strafe** keeps the virtual stick centered while tap strafe is active. This prevents duplicate direction inputs when Steam Input maps the stick to the same keys as the app. When tap strafe ends, the app releases the keyboard directions and returns any held movement to the stick. This option defaults to off and leaves jump timing and the Steam layout unchanged.
- **SnapTap** gives the most recently pressed direction priority when you hold A and D together.
- **Auto Jump** repeats Jump while holding its bind (Space by default). **Jump interval (ms)** is the time between presses and defaults to 30 ms. With Auto Jump off, each physical press sends one jump, including during tap-strafing.
- **Mantle jump** uses the Steam Input layout while you hold the bind (X by default). Turn on **Use app timing** for the experimental app sequence with its own FPS setting (144 by default).
- **Input test** is under **System**. Start capture, press a mapped key, then stop capture and select **Copy trace** to copy up to 300 events. The trace covers mapped inputs and app output requests. Steam Input and Apex events are outside this trace.
- **Rotation timing** shows the average time spent moving in each single direction between diagonals. With the game closed, start capture and slowly roll through all eight directions a few times. For example, moving from A+S through S to S+D measures the time on S alone. If the forward and back bars are short, release the first side key earlier and wait a little longer before pressing the other one. Start a new capture to reset the averages.
- **Fast Loot** repeats `E` while you hold its bind.

## Saving settings

The app saves timing edits after 350 ms without typing. **Save config** applies them immediately or takes you to the first invalid field. A highlighted field needs a whole number at or above its minimum. Until all four fields are valid, the app keeps the previous settings.

| Field | Minimum |
| --- | --- |
| Jump interval | 10 ms |
| Mantle jump app frame rate | 30 FPS |
| Superglide target frame rate | 30 FPS |
| Inspect delay | 5 ms |

Settings live in `%APPDATA%\Rebind\mappingConfig.json`. Saving keeps held movement keys active unless you rebind their direction.

The app writes movement diagnostics in the background to `%APPDATA%\Rebind\logs\movement_debug.log`. It keeps the current file and one backup, `movement_debug.previous.log`, up to 5 MiB each. Older pending entries may be dropped if storage falls behind.

## Build and test on Windows

Run these commands from the project directory with a .NET SDK that can target .NET 8.

```powershell
dotnet run --project tests/Regression.csproj -c Release
dotnet publish Rebind.csproj -c Release
```

The tests simulate the keyboard, mouse and controller and use their own settings directory. Publishing updates `publish\zwroe.exe` and creates **`ReleaseBuild\zwroe.zip`**. The app includes all four portraits. Custom overrides, profiles, logs and debug symbols stay out of the ZIP.

## Artwork

Each tab has a built-in portrait. Movement shows the peace sign, Techniques the witch, Utilities the strawberry and System the original sleeping Konata. All four are embedded in `zwroe.dll` and work offline.

To customize the first three tabs, put `konata-peace.png`, `konata-witch.png` or `konata-strawberry.png` in an `Artwork` folder beside `zwroe.exe` and restart the app. Remove an override to restore that tab's built-in portrait.

PNGitem marks the [peace sign](https://www.pngitem.com/middle/xbwThx_lucky-star-konata-pose-hd-png-download/), [witch](https://www.pngitem.com/middle/xbwbJo_719x800-60823343-58bb-4f0a-b047-7d-lucky-star/) and [strawberry](https://www.pngitem.com/middle/TTwTTbh_konata-izumi-strawberry-hd-png-download/) images in `Assets` for personal use only. Before sharing the source or ZIP publicly, obtain redistribution permission or replace those PNGs with artwork you can distribute and rebuild. The GitHub and Discord marks come from [Simple Icons](https://simpleicons.org/).

## Notes

- Don't buy or sell this config.
---
## Tutorial Video

https://www.youtube.com/watch?v=FQhx3v7y9dY

---

## Screenshots

### In-Game Settings
<img width="709" alt="Settings" src="https://github.com/user-attachments/assets/b0cd76ea-93c5-406c-9c07-ece032f1a96f" />

---

If you want to support, you can [buy me a coffee on Ko-fi](https://ko-fi.com/zwroe).
