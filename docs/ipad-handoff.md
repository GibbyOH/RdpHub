# RDP Hub for iPad: handoff spec

The Windows RDP Hub (.NET 8 WinForms, this repo) is being rebuilt as a native iPad app, with
**remote sessions inside the app** (option A). The user has a Mac with Xcode and a paid Apple
Developer account. iPhone is out of scope.

## What the Windows app does (feature parity target)

- Library of saved PCs in user-made **groups**; sidebar filters: All, Favorites, Recent (30 days), Ungrouped, Online, each group.
- **Sorting**: name, host, group, last connected, date added; ascending/descending; ties fall back to name A-Z then id.
- **Views**: tiles, list, details; optional group headers.
- **Search**: every word must match title, host, group name or user name (case-insensitive).
- **Sessions inside the app**, desktop resized live to the window. Several sessions open at once.
- **Hotkeys**: Ctrl+F1 previous session, Ctrl+F2 next, Ctrl+F3 switcher with thumbnails (arrows + Enter, 1-9 jump, Esc close).
- **Session toolbar**: full screen, Ctrl+Alt+Del, reconnect, disconnect, pin.
- **Network scan**: this device's /24 plus extra CIDRs (default extra: 192.168.0.0/24). Real RDP handshake, not just an open port. **One entry per IP**: a multi-homed server appears once per address. New finds go into a "Discovered" group; IPs already saved (by IP or by a saved name that resolves to it) are skipped.
- **Live status**: TCP connect to the RDP port every 30 s (setting; 0 = off). Green dot + response time.
- **Remote actions**: restart/shutdown, signed-in users (list/sign out/message), run command/script, wake (Hyper-V `Start-VM` on the PC's host or hosts in the "VM Host" group; physical PCs get a Wake-on-LAN packet relayed by an online PC on the same /24). Credentials: the PC's own saved account, then a default admin account.
- Light/dark following the system.

## Data format (keep compatible with Windows)

Windows stores `%APPDATA%\RdpHub\library.json` with System.Text.Json: **camelCase**, enums as **strings**,
GUIDs as lowercase `xxxxxxxx-xxxx-...`, dates as ISO-8601 with offset. Passwords are **never** in this file.

```json
{
  "groups": [ { "id": "0b6c...-...", "name": "VM Host" } ],
  "connections": [
    {
      "id": "5d1e...-...",
      "displayName": "CA01",
      "host": "192.168.50.20",
      "port": 3389,
      "userName": "CONTOSO\\admin",
      "groupId": "0b6c...-...",
      "isFavorite": false,
      "source": "Discovered",
      "addedAt": "2026-10-13T18:22:41.123+00:00",
      "lastConnectedAt": null,
      "macAddress": "00-15-5D-01-02-03",
      "hyperVHost": "hv01"
    }
  ]
}
```

- `source` is one of `Manual`, `WindowsApp`, `LegacyRemoteDesktop`, `Discovered`.
- `groupId`, `userName`, `lastConnectedAt`, `macAddress` and `hyperVHost` may be null or missing. A missing `groups`/`connections` list means empty.
- The title shown is `displayName`, or `host` when that is blank. The address is `host` plus `:port` when the port isn't 3389.
- MAC prefix `00-15-5D` means a Hyper-V VM.
- Deleting a group moves its PCs to Ungrouped. It never deletes them.
- Decode unknown fields leniently, and keep them when re-saving if practical. Windows may add fields later.

Sharing the library between the PC and the iPad: start with **Import/Export library.json** through the Files app.
A linked shared file (iCloud Drive/OneDrive folder) can come later.

## Session engine: FreeRDP 3.x (Apache-2.0)

- Pin **FreeRDP 3.32.2** (the latest release as of 2026-10-12). Upstream still ships `client/iOS` (iFreeRDP, Objective-C) with a CMake superbuild:
  - Build: `cmake -S client/iOS -B build -DCMAKE_TOOLCHAIN_FILE=$PWD/cmake/ios.toolchain.cmake -DPLATFORM=OS64 -DDEPLOYMENT_TARGET=17.0 -G Xcode`.
  - `client/iOS/cmake/ExternalDeps.cmake` builds OpenSSL, plus optional ffmpeg, openh264, opus, png, jpeg and webp.
  - `ExternalFreeRDP.cmake` builds libfreerdp3/libfreerdp-client3/libwinpr3 with `WITH_CLIENT=OFF` and `WITH_INTERNAL_RC4/MD4/MD5=ON`.
  - Its `WITH_VIDEOTOOLBOX=ON` is deprecated and only switches on `WITH_FFMPEG_HWACCEL`. FreeRDP 3.32.2 has no VideoToolbox
    H.264 decoder: its backends are ffmpeg, openh264, mediacodec and mf. Decision: add our own VideoToolbox `h264` subsystem as a patch.
    FFmpeg (LGPL static linking in an App Store app) and OpenH264 (Cisco's patent cover only applies to Cisco's own binaries) are both ruled out.
  - Upstream's CI preload `ci/cmake-preloads/config-ios.cmake` turns off openh264, ffmpeg, webp, cjson, opus, png, jpeg and uriparser. That's a good minimal starting set.
- Recommended packaging is **static** libs, combined with `libtool -static` per platform (device arm64, simulator arm64) into one **xcframework**.
  - Include OpenSSL's libssl/libcrypto in the combined library.
  - The App Store rejects loose `.dylib` files in the bundle. If you stay shared, each library must be wrapped as a framework (upstream's `FixupBundle.cmake` does this).
- Wrap FreeRDP in a small Objective-C/C bridge so Swift never sees FreeRDP headers. Note that upstream's
  `client/iOS` glue is **MPL-2.0** (Thincast), not Apache-2.0. Read it for the API flow only and don't copy it. Upstream references:
  - `client/iOS/FreeRDP/ios_freerdp.m` covers instance/context setup, the connect loop and callbacks.
  - `ios_freerdp_ui.m` handles the GDI buffer and paints.
  - `ios_freerdp_events.m` handles input.
- Settings worth setting:
  - Connection: ServerHostname, ServerPort, Username, Domain, Password.
  - Display: DesktopWidth/Height = view size in points × scale, rounded to even numbers; ColorDepth 32.
  - Graphics: SupportGraphicsPipeline, SupportDisplayControl and DynamicResolutionUpdate on, so resizes go through the `disp` channel. Send the monitor layout after resize, debounced about 200 ms.
  - Security: NLA on.
  - Certificates: use the verify callback to show a trust prompt, and remember the fingerprint per host.
  - Rendering: gdi_init with PIXEL_FORMAT_BGRA32. On EndPaint, push the invalid rect to the view (CALayer contents or Metal).
- Input:
  - Hardware keyboard: translate UIKey HID usage to RDP scancodes and send with `freerdp_input_send_keyboard_event_ex`. Cmd maps to the Windows key.
  - Trackpad/mouse: pointer and hover interactions, with right click and scroll wheel.
  - Touch: a trackpad-style pointer mode.
  - Ctrl+Alt+Del: a toolbar button.
- Run each session on its own thread. Several sessions can be open at once.
- Hotkeys: iPad keyboards often have no F-keys. Support Ctrl+F1/F2/F3, plus the Safari tab conventions: **⌘⇧[ previous, ⌘⇧] next, ⌘⇧\\ switcher**. Use UIKeyCommand with priority over the session.
- Credentials go in the **Keychain** only:
  - Per host: `RdpHub:<host>`.
  - Default admin account: `RdpHub/default-admin-account`.

## Network scan

- Add `NSLocalNetworkUsageDescription` to Info.plist. Broadcast UDP needs Apple's multicast entitlement, so don't depend on it (see Wake).
- The probe sends TPKT + X.224 Connection Request with RDP_NEG_REQ for TLS|CredSSP (19 bytes):
  `03 00 00 13 0E E0 00 00 00 00 00 01 00 08 00 03 00 00 00`
- Parse the reply:
  - `data[0]==0x03` and `(data[5]&0xF0)==0xD0` means it's RDP.
  - Fewer than 19 bytes means classic RDP security.
  - `data[11]==0x02`: a negotiation response. The UInt32 little-endian at offset 15 gives the protocol: 0 Standard, 1 TLS, 2 NLA, 8 NLA-extended.
  - `data[11]==0x03`: a negotiation failure.
- When the reply is TLS/NLA, continue a TLS handshake on the **same TCP stream** and read the server certificate's DNS name (or CN). That name labels the machine; it isn't trusted for anything else.
  - With Network.framework, put an `NWProtocolFramer` *below* TLS that does the X.224 exchange in its start handler and then passes through.
  - Accept any certificate in `sec_protocol_options_set_verify_block` and capture it there.
- Host name check: dot-separated labels of letters, digits and hyphens. Reject IP-looking values and wildcards. Lowercase it and trim any trailing dot.
- If there's no certificate name, fall back to forward-confirmed reverse DNS, then the bare IP.
- Use about 64 concurrent probes with a timeout of about 1.5 s.

## Remote actions (later phase)

On iPad, everything goes over **WinRM** (HTTP 5985).
- Default WinRM rejects unencrypted traffic, so the client must implement **NTLMv2 with message sealing**, the SPNEGO/NTLM `multipart/encrypted` scheme pywinrm uses.
- This needs MD4, HMAC-MD5 and RC4. CryptoKit has `Insecure.MD5`; MD4 and RC4 must be implemented.
- Then use the WS-Man shell lifecycle: Create, Command, Receive, Signal, Delete.
- Restart/shutdown use `Restart-Computer`/`Stop-Computer`, users use `quser`/`logoff`/`msg`, and Wake uses `Start-VM` on the Hyper-V host, or a relay PC on the same /24 sending the magic packet.
- The Windows app's exact PowerShell is in `src/RdpHub.Core/Remote/RemoteBasics.cs` and `WakeScripts.cs`. Ask the Windows session for it.

## Phases

1. **App + library**: XcodeGen or a hand project, SwiftUI with NavigationSplitView, iPadOS 17+.
   - Models and JSON compatible with the format above, plus a store.
   - Groups, sort, views, search, Online filter.
   - Add/edit PC, Keychain credentials, live status, scan, and library import/export.
2. **Engine**: FreeRDP xcframework build script, bridge, session view (render, input, resize), multiple sessions, switcher, hotkeys, toolbar, certificate trust.
3. **Remote actions**: WinRM + NTLM, then restart/shutdown, users, run command, wake.

## Icon

Same as Windows:
- A blue rounded-square tile with a diagonal gradient from #4AA6FF (top left) to #0054C4 (bottom right) and a soft white top highlight.
- A white-outlined front monitor whose screen is filled with #1870DE plus 20% white glass.
- A fainter (60% white) monitor behind it, up and to the right.
- A green dot, #6CCB5F with a #0054C4 ring, at the lower right.
- The generator is `tools/make-icon.ps1` in the Windows repo.

## Ground rules

- Only read-only probes against the user's servers, unless the user starts an action.
- Never write passwords to files or logs.
- Keep FreeRDP's Apache-2.0 notice in the app's acknowledgements.
