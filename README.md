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

- **Macs and other VNC servers** (Edit a PC → Connection type → VNC). Opens a Mac's built-in Screen Sharing, or any VNC server, in a tab with RDP Hub's own VNC client.
  - **On the Mac:** turn on System Settings → General → Sharing → Screen Sharing, and allow your account under "Allow access for". If Remote Management is on instead, use its settings. For a domain (Active Directory) account that signs in to the Mac, choose "Only these users", add the account and give it Observe and Control in its options: "All users" didn't let one in. VNC uses port 5900 unless you type another (`mac-mini.local:5901`).
  - **Signing in:** use an account on the Mac (its user name and password), saved like any other. For a VNC server with only a VNC password, leave the user name empty. A Mac's sign-in sends the password encrypted, but the rest of a VNC session isn't encrypted, so use it on networks you trust (or over a VPN).
  - **The screen** is scaled to fit the tab. Unlike RDP, the Mac keeps its own resolution.
  - **Keys:** Ctrl is Control, Alt is Option, and the Windows key is Command (Windows+C copies, Windows+Space opens Spotlight). Text you copy on the Mac lands on this PC's clipboard, and this PC's clipboard text goes to the Mac when you click into the session.
  - **What works:** online status, the session switcher, full screen (Ctrl+Alt+Break), Wake (if the Mac allows wake for network access) and the agent's session tools (screenshots, keyboard, mouse, recording).
  - **What doesn't:** Windows-only remote actions (Restart, Run command, Signed-in users, sign out, and the agent's PowerShell tools). RDP Hub never sends Windows accounts to a VNC PC: they're left out of wake relays and the Hyper-V host search.
- **Network discovery.** Scans this PC's subnet plus extra ranges (192.168.0.0/24 is preset) for machines that answer an RDP handshake. New ones go into a "Discovered" group. Machines already saved under a name are recognized by IP, so you don't get duplicates.

- **Windows 11 look.** Light and dark themes follow your Windows setting (or pick one in Settings), with your accent colour, a navigation pane, card/list/details views, and Fluent menus and dialogs.
- **Live online status.** Every PC's RDP port is checked every 30 seconds (adjustable or off in Settings): a green dot with the response time, and an **Online** filter.
- **Menu bar** under the title:
  - **File:** add PC, scan, import, script library, credentials, settings.
  - **Script library** (File or Remote menu):
    - Create, edit, rename, duplicate and delete your PowerShell scripts.
    - Built-in scripts are read-only; Duplicate makes an editable copy.
    - "Run on PCs…" opens Run command with the script.
    - Ctrl+S saves, Ctrl+N starts a new script, and Tab indents.
  - **Session:** acts on the tab in front. Ctrl+Alt+Del, reconnect, disconnect, sign out, disconnect all, sign out of all, full screen, switch sessions.
  - **Remote:** acts on the open session's PC, or the PCs selected on Home.
- **Full screen.** Hides the menu bar and tabs. Ctrl+Alt+Break toggles it.
- **Credential profiles** (Credentials in the navigation pane, or File → Credentials…):
  - Save named accounts (a profile name, user name and password) once and use them on any number of PCs.
  - Pick a profile when you edit a PC, or click **Use on PCs…** in the Credentials window to tick the PCs that use it.
  - A PC with a profile signs in with it and uses it for remote actions, ahead of a password saved for that PC alone and the default admin account.
  - **Choose the account when you connect.** The sign-in prompt has an **Account** list: your saved accounts, the password saved for that PC (if any), and **Another account…** to type one. A typed account can be saved to your accounts (named after its user name, or updating the saved account with that user name), and **Always sign in to this PC with this account** makes it the PC's account from then on.
  - **Connect as…** (right-click a PC) shows that prompt even when the PC already has an account, to sign in as someone else this time.
  - Passwords are kept in Windows Credential Manager and never shown again; leave Password empty to keep the saved one. If a sign-in fails, the prompt opens on the account that failed, and a new password typed there replaces the saved one.
  - Tick **Smart card only** for an account that signs in with a smart card or security key. It saves no password, and the user name is optional. Its PCs go straight to the card prompt when you connect. Remote actions on them use the PC's own saved account or the default admin account.
  - Backups leave out profiles and which PCs use them. A PC an AI agent added never uses a profile until you edit it.
- **Smart cards and security keys** (PIV cards, YubiKey in PIV mode, other smart cards with a Windows driver, Windows Hello):
  - Click **Use smart card** in the sign-in prompt. The session opens with the same Windows Security prompt mstsc shows: pick the certificate and enter its PIN. RDP Hub never sees the PIN, and nothing is saved. This works for accounts set to "smart card required". If the card sign-in fails, the tab stays open with the reason; **Reconnect** asks again.
  - For an account that always uses its card, make a **Smart card only** credential profile and give it to the PCs.
  - If Windows' own Remote Desktop Connection saved a password for the PC ("Remember me"), the session signs in with it and never asks for the card. **Forget saved password** removes both RDP Hub's and Windows' saved password for the selected PCs.
  - **Make my smart cards and security keys usable inside the session** passes the card through to the remote PC.
  - **Sign out** on a smart card session first shows the account it found, then asks before signing it out.
  - Remote actions on these PCs still use their saved or default admin account. Using the card for remote actions is planned.
- **Sign in on the PC's own sign-in screen** (edit a PC and tick the option). The session opens on the PC's Windows sign-in screen, as if you were at its keyboard, and you sign in there with a password, PIN or smart card. RDP Hub sends no account. This turns off Network Level Authentication for the connection, so the PC must allow connections without it ("Allow connections only from computers running Remote Desktop with Network Level Authentication" unticked). The PC's saved account or profile is still used for remote actions.
- **AI agent access (MCP)** (File → Agent access (MCP)). Off by default.
  - **Connecting:** agents such as Claude Code connect to RDP Hub's MCP server at `http://localhost:47830/mcp`, using an access token kept in Windows Credential Manager. **Copy setup command** gives the ready-made `claude mcp add` line.
  - **Who:** this PC only, or listed addresses and networks too.
  - **What:** each kind of action is set to **Off**, **Ask me** or **Allow**. The kinds are: viewing PCs, signed-in users, opening sessions, saved scripts, any PowerShell, restart/shut down, sign out/message, wake, editing the library, seeing open sessions' screens, using the keyboard and mouse in open sessions, and recording open sessions.
  - **Ask me:** shows the request with every PC's real address and the full script, to approve or deny. Invisible characters are marked, and the text you see is exactly what runs. It's denied automatically after two minutes.
  - **Agent-added PCs:** always ask, and only use a password saved for that PC.
  - **Log:** every request is written to `agent-log.txt`. For scripts, restarts and shutdowns, sign-outs, messages and wakes, so is what came of it, but never a script's output.
  - **Tools:** list_pcs, list_groups, list_signed_in_users, list_scripts, list_open_sessions, open_session, run_powershell, run_saved_script, restart_pcs, shut_down_pcs, cancel_restart_or_shutdown, sign_out_user, send_message, wake_pcs, add_pc, move_pc, rename_pc, create_group.
  - **Working inside a session** (screenshot_session, click, move_mouse, drag, scroll, type_text, press_keys):
    - Works in the background on a signed-in session: your own tab stays in front and keeps the keyboard, and a minimized RDP Hub stays minimized. The exception is when RDP Hub has to ask you something, which brings its window up. Sessions an agent opens start in a background tab too. The agent takes a screenshot, then clicks and types at points in that picture. Large desktops are scaled down to about 1.1 megapixels.
    - Keys go in through the RDP control's own SendKeys and mouse input as messages to the session, so your own keyboard and pointer aren't used. Typing uses this PC's keyboard layout.
    - Both default to **Ask me**. The prompt says up front that approving covers that signed-in session for 10 minutes; controlling it includes seeing it. The approval ends when the session closes or reconnects, and denying any request from that agent ends all of its approvals.
    - Only one agent at a time can control a session. Others are refused until it has been idle there for 2 minutes, and then have to take a new screenshot first. They can work in other sessions meanwhile. Agents on this PC are told apart by their program and process id, which the approval prompt and log show. Agents inside one program (such as subagents), or on the same other PC, count as one, so give each its own server.
    - One action runs at a time, and none while an approval prompt is open. Clicks use the agent's latest screenshot, so if the desktop has changed size since then, RDP Hub asks the agent for a new screenshot instead of clicking in the wrong place.
    - Sessions to the PC RDP Hub runs on are refused. Screenshots come only from RDP Hub's own windows, never by copying the screen, so windows on top of it (an approval prompt, a password manager) are never sent.
  - **Recording demos** (start_recording, stop_recording):
    - Records a signed-in session to an MP4 in `Videos\RDP Hub`, at up to 1920×1080 and 15 frames a second, using Windows' own H.264 encoder (hardware when there is one). RDP Hub picks the file name; agents can't choose where files go.
    - The agent's pointer is drawn into the video, with a ring on each click, and its moves glide while recording, since the agent's input never moves the real cursor.
    - Defaults to **Ask me**, once per recording; stopping never asks. While recording, the session's tab is marked ●, and the window title starts with "● Recording" when it's in front. It stops when the agent stops it, you choose **Session → Stop recording**, the session ends or its tab closes, after 30 minutes, or when RDP Hub quits (which waits a few seconds for the file to finish).
    - If your Videos folder syncs to OneDrive, recordings are uploaded there too; the approval prompt says so.
    - It keeps recording while you use other tabs or minimize RDP Hub.
    - With the keyboard and mouse an agent can do anything you could do in that session, including running commands, so it gets around the per-script approval for PowerShell. Only allow it for sessions you'd hand over.
- **Backup and restore** (File menu):
  - **Back up PCs and groups…** saves an encrypted `.rdpbackup` file with your groups and PCs, including addresses, ports, MAC addresses, Hyper-V hosts and smart card redirection. It never includes user names, and passwords are never in RDP Hub's files.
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

Download the installer from the [Releases](../../releases) page. The installers are signed by **Quantex Secure LLC**. Windows SmartScreen may still ask about a new release: choose **More info** and check that the publisher is Quantex Secure LLC before you run it. If it shows another publisher or an unknown one, don't run it. If you build it yourself, run `installer\Output\RdpHub-Setup-<version>.exe`. One installer works on Intel/AMD and ARM64 (Snapdragon) PCs and installs the matching native build. `rdphub_arm64_setup_<version>.exe` is a smaller, ARM64-only installer; either one upgrades the other. .NET is included, so nothing else is needed. By default it installs for the current user without an admin prompt; choose "everyone" in the wizard to install for all users. Uninstalling asks whether to keep your saved PCs and settings.

To build the installer (needs [Inno Setup 6](https://jrsoftware.org/isdl.php)):

```bash
powershell -File tools/build-installer.ps1
```

This runs the tests, publishes self-contained x64 and ARM64 builds to `publish\`, and compiles `installer\RdpHub.iss`.

The build signs the app's files, both installers and their uninstallers (needs the Windows SDK's `signtool.exe`):

- **Test builds** (the default) are signed with your GIBSON-CA code signing certificate from your personal certificate store. Only PCs that trust GIBSON-CA treat them as signed.
- **Releases** (`-Release`) are signed with Azure Artifact Signing (settings in `tools\signing.json`). Before building, sign in with `az login` as an account that has the Artifact Signing Certificate Profile Signer role, and install the Artifact Signing Client Tools (`winget install -e --id Microsoft.Azure.ArtifactSigningClientTools`).
- Add `-NoSign` for an unsigned build.

## Run it without installing

```bash
dist/RdpHub.exe
```

Needs the .NET 10 Desktop Runtime and the ASP.NET Core 10 Runtime. Data lives in `%APPDATA%\RdpHub` (`library.json`, `settings.json`). Passwords are kept in Windows Credential Manager under `RdpHub:<host>`, never in those files.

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
