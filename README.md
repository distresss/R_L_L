<div align="center">

# RL Launcher

**Launch Rocket League with any of your Epic accounts in one click.**
Keep the game updated, repaired and backed up, from one small window.

[**Download the latest version**](https://github.com/distresss/R_L_L/releases/latest) · Windows 10 / 11 · Free
<br>

<a href="https://ko-fi.com/distresss">
  <img src="https://raw.githubusercontent.com/distresss/distresss/main/kofi-button.png" alt="Support me on Ko-fi" width="223">
</a>

<!--
  Add a screenshot or two here once you have them:
  1. Upload the images to the repo (for example into a "docs" folder).
  2. Add a line like:  ![RL Launcher](docs/launcher.png)
-->



## What it does

**Multiple accounts.** Add as many accounts as you like, pick one and press Play. Search, pin and reorder them when the list gets long, and the launcher remembers the account you used last.

**Game updates.** Checks for a new Rocket League version and installs it, with a dot on the menu button when one is available.

**Verify / repair.** Checks the game files and repairs missing or corrupted files.

**Guided setup.** A single Setup card shows what the launcher needs and fixes it for you: **Complete setup**, **Repair** or **Verify**, depending on what state things are in.

**Custom files.** Files you add are copied into the game again after every update or repair.

**Backup & restore.** Accounts, settings and custom files in one file, optionally locked with a password.

**BakkesMod support.** Available per account.

**Launcher updates.** Checks for new versions, verifies downloaded updates using a checksum, and allows you to roll back to the previous version.

**Name changer** (optional, off by default). Changes your in-game name while active, and the new name stays set until you update it or turn the feature off. **This is not allowed by Epic's terms and your account could be at risk. Use it only if you accept that.**

## Getting started
<div align="left">
  
1. Download **`RLLauncher.exe`** from the [latest release](https://github.com/distresss/R_L_L/releases/latest) .
2. Put it in its own folder, for example `D:\RLLauncher`. It stores its files next to itself.
3. Start it. If something is missing, the **Setup** card opens. Press **Complete setup** and follow the steps to download Slipstream and Legendary, log in to Epic once (a browser window opens), and link your installed Rocket League.
4. Add an account with the **+** button, choose it from the list and press **Play**.

You need Rocket League installed through Epic Games, and an internet connection for the first setup.

<div align="center">

### Windows says "Windows protected your PC"

The launcher is an independently developed hobby program and isn't signed with a code-signing certificate, so Windows SmartScreen may warn you when starting it.

Before running it, verify the SHA256 checksum against the one published with the release. If you've verified the file and trust its source, you can choose **More info** and then **Run anyway** if SmartScreen blocks it.

To make sure the file is really the one published here, compare its SHA256 checksum with the `.sha256` file from the same release:

```cmd
certutil -hashfile RLLauncher.exe SHA256
```

Compare the resulting 64-character hash with the hash listed in `RLLauncher.exe.sha256`. They should match exactly.

## Updating

The launcher looks for new versions when it starts. If there is one, the **⋯** menu shows **Update launcher**. You can also choose **Check for launcher updates** at any time. After an update the old version is kept, so **Go back to previous version** is always one click away.

## Troubleshooting

**The internet stops working after the name changer was used.**
The name changer switches on a local proxy in Windows while the game runs. If the launcher is closed in a way it can't clean up after, start it again: it switches the proxy off on its own. By hand: *Windows Settings → Network & internet → Proxy → turn off "Use a proxy server"*.

**Something doesn't work and I want to report it.**
Open the **⋯** menu, choose **Copy log**, and paste it into a [new issue](https://github.com/distresss/R_L_L/issues/new). It is meant to hold only error details, but have a quick look before you post it.

**Antivirus complains or the icon takes a moment to appear.**

The launcher is packaged into a single executable, which some antivirus tools may take longer to scan or flag as suspicious. This can happen with unsigned programs.

If your antivirus flags the launcher, verify its checksum and make sure you've downloaded it from the official release page. Do not disable your antivirus protection solely to run the launcher.

## Files the launcher creates

Everything lives next to `RLLauncher.exe`:

| File | What it is |
| --- | --- |
| `<account>.json` | One file per account. **Keep these private.** They can contain login data. |
| `launcher-settings.json` | Pins, recent accounts, last account, BakkesMod path. A `.bak` copy is kept. |
| `launcher.log` | Errors, for bug reports. |
| `legendary-config/` | Epic login for the updater. |
| `custom-files/` | Files you want copied into the game after updates. |

Never share your account files or a backup file with other people.

## Credits and third-party software

RL Launcher builds on the work of others and downloads some of it when you run Setup:

 [Slipstream](https://github.com/jun-eau/Slipstream), starts Rocket League for each account.
 
 [Legendary](https://github.com/derrod/legendary), the command-line Epic Games client used for updates and repairs.
 
 [Titanium.Web.Proxy](https://github.com/justcoders/Titanium-Web-Proxy), used by the optional name changer.
 
 [BakkesMod](https://bakkesmod.com), supported if you use it.

## Disclaimer

RL Launcher is an unofficial, independent project. It is **not affiliated with, endorsed by or supported by Epic Games or Psyonix**. Rocket League and Epic Games are trademarks of their respective owners. Use it at your own risk, and read the terms of the services you use it with.

Copyright © distresss. All rights reserved.
