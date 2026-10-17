# RDP Hub

A personal remote desktop manager that adds the things Windows App doesn't have:

- **Your own groups.** Pick a group in the sidebar to see only its PCs, like the old Remote Desktop app. Groups from the old app are imported automatically.
- **Real sorting and views.** Sort by name, PC name/IP, group, last connected or date added (either direction). Switch between Tiles, List and Details. Click a column header to sort by it, and turn group headers on or off.
- **Sessions inside the app.** Each PC opens in a tab. The remote desktop resizes itself to fit the window, live, as you resize or maximize.
- **Fast switching.**

  | Keys | Action |
  |---|---|
  | `Ctrl+F1` | previous session |
  | `Ctrl+F2` | next session |
  | `Ctrl+F3` | session sidebar (arrows + Enter, `1`–`9` to jump, `Esc` to close) |

- **Network discovery.** Scans this PC's subnet plus extra ranges (192.168.0.0/24 is preset) for machines that answer an RDP handshake. New ones go into a "Discovered" group. Machines already saved under a name are recognized by IP, so you don't get duplicates.

- **Windows 11 look.** Light and dark themes follow your Windows setting (or pick one in Settings), with your accent colour, a navigation pane, card/list/details views, and Fluent menus and dialogs.
- **Live online status.** Every PC's RDP port is checked every 30 seconds (adjustable or off in Settings): a green dot with the response time, and an **Online** filter.
- **Menu bar** under the title:
  - **File:** add PC, scan, import, script library, settings.
  - **Script library** (File or Remote menu):
    - Create, edit, rename, duplicate and delete your PowerShell scripts.
    - Built-in scripts are read-only; Duplicate makes an editable copy.
    - "Run on PCs…" opens Run command with the script.
    - Ctrl+S saves, Ctrl+N starts a new script, and Tab indents.
  - **Session:** acts on the tab in front. Ctrl+Alt+Del, reconnect, disconnect, sign out, disconnect all, sign out of all, full screen, switch sessions.
  - **Remote:** acts on the open session's PC, or the PCs selected on Home.
- **Full screen.** Hides the menu bar and tabs. Ctrl+Alt+Break toggles it.
- **Smart cards and security keys** (PIV cards, YubiKey in PIV mode, other smart cards with a Windows driver, Windows Hello):
  - Edit a PC and set **Sign in with: Smart card or security key**. Windows asks you to pick the certificate and enter its PIN when you connect, and no password is saved. This works for accounts set to "smart card required".
  - **Make my smart cards and security keys usable inside the session** passes the card through to the remote PC.
  - **Sign out** on a smart card session first shows the account it found, then asks before signing it out.
  - Remote actions on these PCs still use their saved or default admin account. Using the card for remote actions is planned.
- **Backup and restore** (File menu):
  - **Back up PCs and groups…** saves an encrypted `.rdpbackup` file with your groups and PCs, including addresses, ports, MAC addresses, Hyper-V hosts and sign-in method. It never includes user names, and passwords are never in RDP Hub's files.
  - The file is protected with a password you choose: AES-256-GCM, with the key derived using PBKDF2-SHA256 (600,000 rounds, random salt). A forgotten password can't be recovered.
  - **Restore from backup…** either **adds missing** groups and PCs, keeping everything you have, or **replaces all**. Replace all first saves the current library to `%APPDATA%\RdpHub\backups`.
  - Restore also accepts older unencrypted backups and a plain `library.json`, for example from another PC or the iPad app. Entries with an invalid address or port are left out, and the restore window lists the PCs before anything is saved.
- **Disconnect vs sign out.**
  - **Disconnect** leaves your Windows session and its apps running for next time.
  - **Sign out** ends it after asking. It uses the session's own account, then the admin fallbacks like other remote actions (SMB, port 445).
  - **Quitting** with sessions open asks whether to disconnect all, sign out of all, or stay.
- **Switcher thumbnails.** Ctrl+F3 shows a picture of each open session. A session's picture is taken when you leave it or open the switcher.

- **Remote actions** (right-click → Remote):

  | Action | What it does | Uses |
  |---|---|---|
  | Restart / Shut down | Optional delay, a message to signed-in users, and force-close; works on a whole selection; can be cancelled | The remote shutdown API (SMB, port 445) |
  | Signed-in users | List, sign out, or message a session | Remote Desktop Services API (SMB, port 445) |
  | Run command | Built-in or saved PowerShell snippets, run in parallel; shows each PC's output | WinRM (port 5985) |
  | Wake up / start | **VMs:** started with `Start-VM` on their Hyper-V host (the PC's own host first, then the hosts group). **Physical PCs:** a Wake-on-LAN packet, relayed by a PC on the same subnet when they're behind a router | WinRM, plus UDP broadcast |

  - **Accounts:** each action runs as the PC's own saved account, then the default admin account (Settings → Remote actions), and asks if the PC still refuses.
  - **Hyper-V hosts:** taken from a group named "VM Host" automatically, or a group you pick in Settings.
  - **MAC addresses:** learned automatically while PCs are online.

## Install it

Download the installer from the [Releases](../../releases) page. The installers aren't code-signed yet, so Windows SmartScreen asks first: choose **More info → Run anyway**. If you build it yourself, run `installer\Output\RdpHub-Setup-<version>.exe`. One installer works on Intel/AMD and ARM64 (Snapdragon) PCs and installs the matching native build. `rdphub_arm64_setup_<version>.exe` is a smaller, ARM64-only installer; either one upgrades the other. .NET is included, so nothing else is needed. By default it installs for the current user without an admin prompt; choose "everyone" in the wizard to install for all users. Uninstalling asks whether to keep your saved PCs and settings.

To build the installer (needs [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```bash
powershell -File tools/build-installer.ps1
```

This runs the tests, publishes self-contained x64 and ARM64 builds to `publish\`, and compiles `installer\RdpHub.iss`.

## Run it without installing

```bash
dist/RdpHub.exe
```

Needs the .NET 8 Desktop Runtime. Data lives in `%APPDATA%\RdpHub` (`library.json`, `settings.json`). Passwords are kept in Windows Credential Manager under `RdpHub:<host>`, never in those files.

To rebuild:

```bash
dotnet publish src/RdpHub -c Release -o dist
```

Hotkeys and the keyboard mode can be changed in `settings.json` under `hotkeys` and `keyboardHookMode`. The default keyboard mode, 0, keeps Windows-key shortcuts on your PC, which keeps the switching hotkeys reliable.

## What the reverse engineering found (Windows App 2.0.1482)

Evidence came from the installed package and its data folder. Nothing in Windows App was modified.

| Question | Finding | Basis |
|---|---|---|
| Can Windows App be patched? | No. It is a Store-signed MSIX (`MicrosoftCorporationII.Windows365`) in protected `WindowsApps`. Any change breaks its signature. | Observed (`Get-AppxPackage`, SignatureKind = Store) |
| What is it built with? | .NET + WinUI 3 (`wnc\Windows365.dll`, `Microsoft.WinUI.dll`, `NxtClient.ConnectUI.UI.WinUI3.dll`), using the same RDP stack as mstsc (`msrdc\rdclientax.dll`, `RdCoreSdk.dll`). | Observed (file inventory) |
| How does it sort and filter? | Its UI assemblies define a single `SortDirection` (Ascending/Descending), a `SortToolView`, a `FilterToolView` with `FilterAll`, and `IDeviceGroupViewModel`. There is no user-defined group type. | Observed identifiers; that groups are fixed by source/type is an inference |
| Where are saved PCs stored? | `LocalState\LocalResources\{id}.model`, encrypted with DPAPI (header `01000000 D08C9DDF…`). | Observed header; contents not decrypted |
| How does RDP Hub import them? | From the plain `.rdp` + `.json` pair Windows App writes to `LocalCache\LaunchFiles` each time a PC is opened (`full address`, `WorkspaceDisplayName`). Only ids matching a saved local PC are imported. PCs that were never opened in Windows App have no launch file and won't import. | Observed |
| Old Remote Desktop app | Plain DataContract XML: `RemoteDesktopData\groups\*.model` (GroupModel/Name) and `LocalWorkspace\connections\*.model` (DesktopModel with HostName, FriendlyName, GroupId). Saved-credential files are not read. | Observed |

## Layout

- `src/RdpHub.Core`: models, storage, importers, subnet/RDP scanner, sorting and filtering. UI-free, covered by `tests/RdpHub.Core.Tests`.
- `src/RdpHub`: the WinForms app. It embeds `mstscax.dll` through `interop/` (generated with `AxImp.exe C:\Windows\System32\mstscax.dll`).

## License

RDP Hub is free to download and use, for personal or business use, and you may share unmodified copies. It isn't open source: you may not modify it, reuse its code, or distribute changed versions. See [LICENSE](LICENSE) for the full terms.
