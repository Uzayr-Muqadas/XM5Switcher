# XM5 Switcher

![XM5 Switcher icons](Assets/icons_sheet.png)

A Windows tray app that switches Sony WH-1000XM5 headphones between a PC and an iPhone based on what you're actually doing, instead of whichever device last made a sound.

Sony's built-in multipoint hands audio to whichever device starts playing first, so a notification or a muted autoplay video can steal your headphones. XM5 Switcher works out where you are from PC activity and iPhone Shortcuts, then has the PC release or reclaim its audio link.

## Features

- Detects intent from PC input, PC lock state and PC media playback
- iPhone Shortcuts integration over the local network (token-protected)
- Global hotkey (Ctrl+Alt+H) and tray controls for manual switching
- Cooldown and manual-hold logic to stop flip-flopping
- No admin rights, no drivers, no Sony app dependency

## How it works

```
 iPhone Shortcuts ──HTTP──▶ ┌──────────────────────┐
                            │  XM5 Switcher (PC)   │
 PC input / lock / media ─▶ │  intent engine       │ ──▶ connect / disconnect PC audio link
                            └──────────────────────┘
                                                       XM5 multipoint keeps the iPhone
                                                       linked, so it takes over instantly
```

The PC never controls the iPhone. It drops or restores its own A2DP and Hands-Free connection using the Bluetooth audio one-shot reconnect/disconnect kernel-streaming property (the same call behind the "Connect" button in Windows Sound settings).

### Decision rules

| Situation | Result |
|---|---|
| PC idle for `IdleSecondsToRelease` and no app using audio or the mic (off by default) | → iPhone |
| PC locked (Win+L) | → iPhone |
| Typing / clicking for `ActiveSecondsToClaim` (3s) within `ActiveWindowSeconds` (5s) | → PC |
| Media started on PC while you're at it | → PC |
| PC unlocked | → PC |
| iPhone Shortcut `/phone` (media app opened) | → iPhone, PC input ignored for `PhoneGraceSeconds` |
| iPhone Shortcut `/pc` (media app closed) | no switch by itself; ends any hold so PC use can take them back |
| Ctrl+Alt+H or double-click tray icon | toggle, auto mode held |

Plain mouse movement never counts as using the PC, so a nudged mouse won't take the headphones back. Only key presses, clicks and scrolling count (read passively via Raw Input, no hooks). A cooldown stops it flip-flopping.

## Setup

1. In Sony's Sound Connect app, turn on **Connect to 2 devices simultaneously**. Pair the headphones with the iPhone and the PC.
2. Install the .NET 6 SDK or newer if needed: `winget install Microsoft.DotNet.SDK.8`
3. Run from this folder:
   ```
   dotnet run
   ```
   or build an exe:
   ```
   dotnet publish -c Release -r win-x64 --self-contained false -o publish
   ```
4. Allow it through Windows Firewall on **private** networks when prompted.
5. Tray icon → **Show detected devices**: check your XM5 appears and `DeviceName` in the config matches.

To launch at login, put a shortcut to `XM5Switcher.exe` in `shell:startup`.

## iPhone Shortcuts

Tray icon → **iPhone Shortcut URLs** shows your URLs (with your token) and copies them to the clipboard. Send them to your phone.

Give the PC a reserved IP in your router so the URLs don't change.

**Hand to iPhone when you open a media app**
1. Shortcuts → Automation → New → **App** → choose Spotify, YouTube, Podcasts etc. → **Is Opened** → **Run Immediately**.
2. Action: **Get Contents of URL** → `http://<pc-ip>:5137/phone?token=<token>`

**Release the hold when you close it (optional)**
1. Same as above but **Is Closed**.
2. URL: `.../pc?token=<token>`

Leaving an app (even pulling down Notification Centre) doesn't switch the headphones back. They return to the PC when you actively use it.

**Manual toggle**
- New Shortcut with **Get Contents of URL** → `.../toggle?token=<token>`. Add it to the home screen, or set it to Back Tap (Settings → Accessibility → Touch → Back Tap).

**NFC tag on your desk (optional)**
- Automation → **NFC** → scan tag → `.../pc?token=<token>`

## Config

`config.json` sits next to the exe (tray → **Open config**). Restart the app after editing it.

| Key | Default | Meaning |
|---|---|---|
| `DeviceName` | `WH-1000XM5` | Part of the headphones' Windows name |
| `IdleSecondsToRelease` | 0 (off) | Idle time before handing to the iPhone. Never fires while any app is using audio or the mic (e.g. a Discord call) |
| `ActiveSecondsToClaim` | 3 | Seconds of typing/clicking needed to take them back... |
| `ActiveWindowSeconds` | 5 | ...within this window |
| `CountMouseClicks` | true | Count clicks and scroll as activity (movement never counts) |
| `CooldownSeconds` | 8 | Minimum gap between automatic switches |
| `ManualHoldMinutes` | 10 | How long a hotkey/tray switch pauses auto mode |
| `PhoneGraceSeconds` | 5 | After the iPhone takes over, PC input is ignored this long |
| `SwitchOnLock` | true | Lock → iPhone, unlock → PC |
| `ShowNotifications` | true | Balloon on each switch |
| `PhonePort` | 5137 | Port for iPhone Shortcuts |
| `Token` | generated | Secret for Shortcut URLs, created on first run |

## Limitations

- While the PC holds the headphones, an iPhone notification can still grab them. That's the headphones' own multipoint behaviour. A Focus mode on the iPhone prevents it.
- In iPhone mode, PC audio falls back to your next default output device.
- The Shortcut listener is plain HTTP on your LAN; the token stops casual misuse but don't expose the port to the internet.

## Icons

The tray icon shows who has the headphones: **blue with a monitor** for the PC, **pink/orange with a phone** for the iPhone. Icons are generated by `Assets/make_icons.py` (Pillow).

## Tech

C# / .NET 6+, WinForms tray, Win32 SetupAPI + `IOCTL_KS_PROPERTY` (Bluetooth audio), Raw Input, `GetLastInputInfo`, WinRT `GlobalSystemMediaTransportControlsSessionManager`, raw `TcpListener` HTTP server.
