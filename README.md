<div align="center">

# RL Launcher

**Launch Rocket League with any of your Epic accounts in one click.**
Keep the game updated, repaired and backed up, from one small window.

[**Download the latest version**](https://github.com/distresss/R_L_L/releases/latest) · Windows 10 / 11 · Free

<a href="https://ko-fi.com/distresss">
  <img src="https://raw.githubusercontent.com/distresss/distresss/main/kofi-button.png" alt="Support me on Ko-fi" width="223">
</a>

</div>

## Features

**Multiple accounts:** Manage multiple Epic accounts, search, pin, reorder and switch between them.

**Updates & repair:** Update Rocket League or verify and repair its files.

**Guided setup:** Get everything configured through a single Setup card.

**Mod Manager:** A built-in mod manager with three tabs, with no separate setup: the signed game package keys it needs are downloaded and verified automatically. Game files are checked against the official Epic/Legendary file manifest, so mods keep working after game updates that change stock files.

General: Auto GG, hide demolition effects, performance mode (lowers graphics settings for more FPS while keeping your resolution and other personal settings, and reapplies before launch) and manage custom game files that are kept across game updates and repairs.
Colors: Customize flip reset shockwave colors and create custom primary and secondary garage color palettes. Generate gradients between the first and last colors in a palette with one click.
Arena: Choose the arena displayed directly in the main menu as your lobby background, or select which arena to play your matches in.

**Backup & restore:** Back up accounts, settings and custom files, optionally password-protected.

**BakkesMod:** Optional support, configurable per account.

**Launcher updates:** Checks for new versions, verifies downloaded updates using a checksum and allows you to roll back to the previous version.

**Name changer:** Optional name changing while enabled. Not allowed by Epic's terms and may put your account at risk.

## Getting started

1. Download **`RL-Launcher.exe`** from the [latest release](https://github.com/distresss/R_L_L/releases/latest).
2. Put it in its own folder, for example `D:\RLLauncher`. It stores its files next to itself.
3. Start it. If something is missing, the **Setup** card opens. Press **Complete setup** and follow the steps to download Slipstream and Legendary, log in to Epic once (a browser window opens), and link your installed Rocket League.
4. Add an account with the **+** button, choose it from the list and press **Play**.

You need Rocket League installed through Epic Games, and an internet connection for the first setup.

### Windows says "Windows protected your PC"

The launcher is an independently developed hobby program and isn't signed with a code-signing certificate, so Windows SmartScreen may warn you when starting it.

Before running it, verify the SHA256 checksum against the one published with the release. If you've verified the file and trust its source, you can choose **More info** and then **Run anyway** if SmartScreen blocks it.

To make sure the file is really the one published here, compare its SHA256 checksum with the `.sha256` file from the same release:

```cmd
certutil -hashfile "RL-Launcher.exe" SHA256
```

Compare the resulting 64-character hash with the hash listed in `RL-Launcher.exe.sha256`. They should match exactly.

## Updating

The launcher looks for new versions when it starts. If there is one, the **⋯** menu shows **Update launcher**. You can also choose **Check for launcher updates** at any time. After an update the old version is kept, so **Go back to previous version** is always one click away.

Rocket League updates done through the Epic Games Launcher are recognised automatically: the launcher refreshes Legendary's install record before checking for updates, so it doesn't offer an update that is already installed.

## Troubleshooting

**The internet stops working after the name changer was used.**

The name changer switches on a local proxy in Windows while the game runs. If the launcher is closed in a way it can't clean up after, start it again: it switches the proxy off on its own. By hand: *Windows Settings → Network & internet → Proxy → turn off "Use a proxy server"*.

**Something doesn't work and I want to report it.**

Open the **⋯** menu, choose **Copy log**, and paste it into a [new issue](https://github.com/distresss/R_L_L/issues/new). It is meant to hold only error details, but have a quick look before you post it.

**Antivirus complains or the icon takes a moment to appear.**

The launcher is packaged into a single executable, which some antivirus tools may take longer to scan or flag as suspicious. This can happen with unsigned programs.

If your antivirus flags the launcher, verify its checksum and make sure you've downloaded it from the official release page. Do not disable your antivirus protection solely to run the launcher.

## Files the launcher creates

Everything lives next to `RL-Launcher.exe`:

| File | What it is |
| --- | --- |
| `<account>.json` | One file per account. **Keep these private.** They can contain login data. |
| `launcher-settings.json` | Pins, recent accounts, last account, BakkesMod path. A `.bak` copy is kept. |
| `launcher.log` | Errors, for bug reports. |
| `legendary-config/` | Epic login for the updater. |
| `custom-files/` | Files you want copied into the game after updates. |

The Mod manager also keeps its data in your Windows profile:

| Folder | What it is |
| --- | --- |
| `%LocalAppData%\RLLauncher\GameMods\` | Mod manager settings and the backups of the original game files. |
| `%LocalAppData%\RLLauncher\GameMods\Keys\` | The signed Rocket League package keys the Mod manager downloads. A copy already downloaded by RocketSwap is imported once; RocketSwap's own folder is left alone. |

Never share your account files or a backup file with other people.

## Credits

RL Launcher builds on the work of others and downloads some of it when you run Setup:

- [Slipstream](https://github.com/jun-eau/Slipstream), starts Rocket League for each account.
- [Legendary](https://github.com/derrod/legendary), the command-line Epic Games client used for updates and repairs.
- [RocketSwap](https://github.com/RocketSwapDev/RocketSwap), publishes the signed Rocket League game package keys the Mod manager downloads. Portions of the Mod manager's Instant Suite/Auto GG, appearance/arena/lobby patching, backup/safety code and package-key verification/import logic are derived from or adapted from RocketSwap, which is licensed under GPL-3.0. `InstantSuite.as` is included unmodified apart from its added header, and `InstantSuite.abc` is included unmodified. See [NOTICE](NOTICE) for attribution and the changes made.
- [RLUPKTools](https://github.com/CrunchyRL/RLUPKTools) (Crunchy and JFXJ), original authors of `rl_upk_editor.py`. The Mod manager's UPK container, package parsing and repacking helpers are ported from it. See [NOTICE](NOTICE) for attribution and the changes made.
- [Titanium.Web.Proxy](https://github.com/justcoders/Titanium-Web-Proxy), used by the optional name changer.
- [BakkesMod](https://bakkesmod.com), supported if you use it.

## Disclaimer

RL Launcher is an unofficial, independent project. It is **not affiliated with, endorsed by or supported by Epic Games or Psyonix**. Rocket League and Epic Games are trademarks of their respective owners. Use it at your own risk, and read the terms of the services you use it with.

## License

RL Launcher is free software: you can redistribute it and/or modify it under the terms of the
GNU General Public License as published by the Free Software Foundation, either version 3 of the
License, or (at your option) any later version. See [LICENSE](LICENSE) for the full license text
and [NOTICE](NOTICE) for third-party attribution, including RocketSwap and RLUPKTools (Crunchy and JFXJ), and the changes made.

Copyright (C) 2026 distresss.
