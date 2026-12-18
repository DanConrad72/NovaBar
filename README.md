# NovaBar: a lightweight smart dock for Windows

## Install
NovaBar is installed in `%LOCALAPPDATA%\Programs\NovaBar`, and no admin rights are needed. It has:
- a **NovaBar** icon on the Desktop and in the Start menu. Click it to open **Customize**; if the dock isn't running, it starts first.
- a **NovaBar** icon in the hidden-icons tray (the dock's ⌃ button) while it runs: click it to open **Customize**, right-click for the NovaBar menu.
- only ever one NovaBar running: launching it again (from any icon) just opens Customize in the dock that's already running.
- automatic start the moment you sign in (a per-user Task Scheduler logon task, so it doesn't wait behind other startup apps). Turn this off in Customize → Behavior.
- an entry in **Settings → Apps → Installed apps**, so you can uninstall it like any app. There's also a button in Customize.

## Sharing NovaBar
Send people `NovaBar.exe` (about 2.4 MB) from [Releases](https://github.com/DanConrad72/NovaBar/releases/latest) or your own `dist` folder, or `NovaBar.zip`, which also holds a short read-me for them. When they double-click it, NovaBar offers to install itself; *No* just runs it without installing.
- **None of your data is in it.** Your settings, pinned apps, schedule, drawer groups, favorites and notes live in *your* `%APPDATA%\NovaBar` folder, never in the exe. Each person starts fresh: pinned apps are picked from the apps on their own PC, and the Claude usage widget starts hidden unless they use Claude Code.
- They need the free **.NET 10 Desktop Runtime**. If it's missing, Windows says so and links to the download.
- The exe isn't code-signed, so Windows SmartScreen may warn the first time: **More info → Run anyway**.
- Running a newer `NovaBar.exe` on a PC that already has NovaBar offers to update it; settings are kept.

## Using it
| Element | Left-click | Right-click |
|---|---|---|
| ✦ launcher | Start menu | NovaBar menu: **Customize dock…**, blur, exit |
| Desktops (1 2 +) | a number: go to that virtual desktop (the one you're on is lit); **+**: a new desktop. Scroll on it to step left or right | Task View, new desktop, close this desktop (its windows move to the next one), multitasking settings |
| Claude usage widget | refresh now (renews an expired login; signs you in again if needed) | |
| CPU / RAM widget | The Performance window (see below) | |
| Network widget (↓ ↑) | The Performance window's **Network** tab | |
| App icon | open / focus / minimize; with 2+ windows, live previews let you choose one | window list, pin/unpin, close |
| App icon (hover) | the icon grows smoothly (its neighbours a little) and the dock widens with it; live previews of its windows, like the Windows taskbar. Click one to switch, × or middle-click to close. Only app icons react to hovering: the widgets stay as they are until clicked. Turn the growing off or change how big it gets in Customize → Appearance (*Grow app icons under the mouse*, *Hover size*) | |
| App icon (middle-click) | new window | |
| Wi-Fi / Bluetooth icons | Windows Quick Settings | network, Bluetooth and sound settings |
| Now playing: art / title | bring the playing app to the front | |
| Now playing: ⏮ ⏯ ⏭ | previous / play-pause / next | |
| Brightness / volume icons | brightness + volume sliders (scroll on them to adjust) | |
| Schedule | edit events | |
| ⌃ chevron | open the hidden tray icons (apps running in the background); hides again when you're done | NovaBar menu |
| Clock | Windows calendar + notifications (Win+N) | |

**Drag to rearrange:** drag any app or widget along the dock. Dropping a running app among your pinned apps pins it at that spot. The order is saved automatically.

**Brightness** works over DDC/CI, the same channel your monitor's buttons use. If your monitor has a "DDC/CI" option in its on-screen menu, it must be on.

**Desktop clock:** a big clock with the date sits on your desktop, over the wallpaper and under your windows (clicks go straight through it to the desktop). It comes in two styles: *Weekday* (the default: the weekday in big, widely spaced capitals, with the date and time in small spaced letters below it) and *Big time* (large thin digits with the date underneath). The font is Bahnschrift Light, which comes with Windows; type the name of any other font you have installed (for example Anurati) to use it instead. Customize → *Desktop clock* turns it on or off and sets its style, font, position (top, center, top left, top right), its size and whether it shows seconds; it follows the dock's 12/24-hour setting. It redraws once a minute (once a second with seconds on) and stays put on the desktop through *Show desktop* (Win+D).

**The little wizard** is a tiny, detailed chibi pixel-art apprentice wizard (big shiny amber eyes, black hair, a teal pointed hat with a star and a purple band, a knitted teal scarf, a purple cloak with gold clasps and hem, a belt, little brown boots and a sparkly wand) who lives on top of the dock. On his own he walks around, blinks, casts sparkle spells, dances, floats in the air, spins, reads a little book (turning the pages), and yawns before taking a nap.
- **Hover** over him: he turns to you and waves. When he's standing still he watches your mouse.
- **Click** him: he hops and casts a spell (or wakes up if he's asleep).
- **Drag** him anywhere, and **throw** him: let go mid-swing and he flies, bounces off the screen edges and falls back onto the dock. After a hard throw or a long fall he's dizzy for a moment, with stars circling his head.
- **Right-click** him: cast a spell, wave, dance, float, spin, read a book, take a nap, walk the other way, send his owl off (or call it back), or hide him.

**His cage** sits in the bottom-left corner of the screen, level with the dock. Drag the wizard over it (it glows) and let go, throw him into it, or right-click him → *Put him in the cage*, and the door clangs shut. Inside he paces, rattles the bars, naps, watches your mouse and waves; his owl perches on the cage's ring. Click him and he rattles the bars at you. To let him out, drag him out of the cage, double-click the cage, or right-click it → *Let him out*. NovaBar remembers if he's locked in.
- **No cage:** Customize → Behavior → *Pet cage in the bottom-left corner*, the NovaBar menu → *Pet cage*, or right-click the cage → *Put the cage away*. Whoever is locked in jumps out onto the dock and the cage goes; switch it back on and it returns, empty.

**His owl** is a little tawny owl that sits on the tip of his hat. It blinks and looks around, sometimes flutters up and settles back down, and every so often **flies around**: it takes off, swoops and circles above the dock near the wizard (flapping on the way up, gliding on the way down), then flies home and lands on the hat. Click it mid-flight to call it home, or right-click the wizard → *Let the owl fly around*. It also flaps its wings when he's carried, thrown or dancing, and sleeps when he naps. Click the owl and it hoots.
- **Turn him off or on:** Customize → Behavior → *Little pixel wizard walking on the dock*, or the NovaBar menu → *Little wizard on the dock*.

**The two kids** are a sister and brother who walk the dock with the wizard, drawn in the same detailed chibi pixel-art style:
- **The sister** has copper-auburn hair in a high bouncy ponytail with a yellow scrunchie and headband, big green eyes, a chunky mustard knit sweater with a little ringed-planet emblem, a teal pleated skirt, white socks and red sneakers. Her trick is throwing confetti.
- **The brother** has messy black hair under a green cap with a gold compass badge, warm brown eyes and freckles, an orange zip-up vest over a grey tee, khaki cargo shorts and blue high-tops. His trick is looking through a brass spyglass.

They do everything the wizard does except float: walk, blink, wave, dance, spin, read, nap, get carried and thrown, and go into the cage. They also keep finding each other. When they're far apart one walks over, and when they meet they wave and sometimes dance together. Right-click either one for their menu, including *Go and find her brother* / *his sister*. The cage holds one pet at a time, any of them, and remembers who's inside.
- **Turn each one off or on separately:** Customize → Behavior → *The sister walking on the dock* / *The brother walking on the dock*, the NovaBar menu → *The sister on the dock* / *The brother on the dock*, or right-click the kid → *Hide her* / *Hide him*. The wizard keeps his own switch. With only one kid out, they wander on their own; turn the other back on and they find each other again.

**Claude** is a little terracotta critter with a square body, stubby arms, four legs and two square eyes, drawn in the same pixel-art style with soft shading, a shine, rosy cheeks and its own expressions. It scuttles along the dock on its four legs and does everything the kids do, and its trick is *Have an idea* (an arm shoots up, sparkles). **Double-click it to open the Claude desktop app**, or bring it to the front if it's already open (right-click → *Open Claude* does the same). If the app isn't installed, the download page opens instead.
- **Turn it off or on:** Customize → Behavior → *Claude walking on the dock*, the NovaBar menu → *Claude on the dock*, or right-click it → *Hide Claude*.

He hides with the dock during full-screen games and videos and stops completely while the screen is off. He costs well under 1% of one CPU core.

**The Network widget** shows how fast you're downloading and uploading right now, updated every second, with a Wi-Fi or Ethernet icon. It counts only your real adapters (Wi-Fi, Ethernet), not VPNs or virtual ones, so nothing is counted twice. Click it for the Network tab below. Turn it off or move it in Customize → Dock layout.

**The Performance window** opens above the CPU / RAM widget (or the Network widget) when you click it, and updates live every 1.5 seconds:
- **CPU and memory** cards with the last minute and a half as a graph (full the moment the window opens), and a status chip: *Running smoothly*, *Working hard* or *Under heavy load*. The CPU card names the busiest app; the memory card shows how much is used and free.
- Three tiles: how many apps are open, how many are running in the background (click either to jump to that list), and how many processes there are.
- **Suggestions:** smart advice on what to close for more speed, best first. It looks at whichever of CPU or memory is under pressure and explains each one, for example an app running in the background with no window, a game launcher idling, a browser with lots of tabs, or a sync app (and what ending it means). It also says how much closing them would free in total. *Close app* asks the app to close normally, so it can save your work. *End task* force-quits, and it needs a second click to confirm. *Keep it* hides the suggestion. **Close all** in the summary bar closes every suggested app at once: click it, then click again within 4 seconds to confirm. Apps with a window are asked to close (they can still save your work), and apps with no window are ended. Windows' own processes, NovaBar and the app you're using are never suggested.
- **Heaviest:** every app ranked by how hard it works your PC (CPU and memory together), with Windows' own processes grouped into one row that can't be closed.
- **Background:** your apps with no window open (tray apps, helpers and updaters), heaviest first. Point at any row to close or end it.
- **Storage:** every drive in the PC and any plugged-in USB drive, with a bar and how much is free (amber from 75% full, red from 90%). Click a drive to open it. When a drive is 90% full, the tab turns red and shows how full it is, and a note offers a **Free up space** button that opens Windows' Storage settings.
- **Network:** the window becomes a network view (the CPU and memory cards step aside while it's open): your connection (Wi-Fi name and signal bars, or Ethernet, the link speed, your PC's address, and whether Windows treats the network as private); download and upload over the last minute, with the peak and the same speed in Mbps (the unit internet plans use); **ping** to your router and to the internet (1.1.1.1, a free public server run by Cloudflare that's always on and answers from nearby, so it's a fair yardstick), the middle of three tries; and a one-line verdict: online and responsive, a weak Wi-Fi signal, a slow connection, or where the problem is when something's down (your router, or past it). **Devices on your network** lists what this PC has recently talked to: your router (click it to open its settings page), this PC, and other devices with their names when your router knows them. Devices with a private (randomized) address are usually phones, tablets or laptops. **Scan** pings each address on your network once so the rest show up. The device list and Scan only work on networks Windows treats as private, never on public Wi-Fi, and nothing is checked while the tab is closed. Windows shares the Wi-Fi name and signal only with apps allowed to use location; if they're hidden, a link opens that setting.
- *Task Manager* is one click away in the corner. Click outside the window, or the widget again, to close it. It measures only while it's open, using the same fast kernel query Task Manager uses.

Smart alerts pop up above the dock when RAM stays above 90%, CPU stays pinned, the battery drops to 20% or lower, or an event starts within 10 minutes.

## Screen mirroring (watch your PC on your phone)
Customize → **Screen mirroring** → **Start mirroring** shows a QR code. Scan it with your phone's camera, check that the 4-digit code on the phone matches the one NovaBar shows on the PC, and click **Allow**. The phone's browser then shows your screen live (with the mouse pointer); pinch to zoom, tap for *Full screen*. No app is needed on the phone, and nothing goes through the internet: the picture goes straight from the PC to the phone over your own Wi-Fi.
- **Picture:** *Smooth* (smaller, up to 12 frames a second), *Balanced* (1280 px wide, up to 8) or *Sharp* (full size, up to 5). Frames are only made while the phone is watching, and an unchanged screen isn't sent again.
- **Stop by itself after:** 15 min, 30 min, 1 hour or 2 hours.

It's built to be safe:
- **Off until you press Start.** Nothing listens on the network and nothing captures the screen until then.
- **Private networks only.** It refuses to start on a network Windows treats as *Public* (café, airport, hotel Wi-Fi). If your home Wi-Fi is set to Public, change it in Settings → Network & internet → Wi-Fi → your network → *Network profile type: Private*. It only answers devices on the same local network as the PC.
- **You approve every phone.** The QR code holds a random one-time code that's replaced every 3 minutes and only works while Customize shows it. Nothing is shown until you click **Allow** on the PC, and both screens show the same 4-digit code so you can tell it's your phone. If you don't answer within 60 seconds, the answer is no. One phone at a time.
- **View only.** The phone can't click, type or open anything; NovaBar has no code to accept input from it.
- **Stopped from Customize.** While a phone watches, Customize → Screen mirroring shows who's watching, with **Stop mirroring**. There's no on-screen badge (reopen Customize from the tray icon or the dock's menu). As safety nets it also ends by itself at the time limit, when you lock the PC or the screen turns off, when the phone closes the page or stops watching for 30 seconds, and when NovaBar exits.
- **Locked down.** The phone gets its own random key, tied to its address. After 10 wrong codes or keys, mirroring shuts down. The page runs only its own script under a strict Content-Security-Policy, and requests that don't name the PC's address are refused, so websites can't reach it.
- The first time, Windows may ask whether NovaBar may use the network: allow **Private networks** only. The picture travels unencrypted inside your home network, one more reason it never runs on public Wi-Fi.

### Android phone → this PC
Pick **Direction: Android phone → this PC** in the same card. A phone's web browser can't share the phone's screen (Chrome on Android and Safari on iPhone don't support it), so this uses Windows' own Miracast receiver, the **Wireless Display** app, instead of a QR code:
1. **One-time setup:** NovaBar shows *Open Optional features*. Choose *View features* (or *Add a feature*), search for **Wireless Display** and install it. NovaBar notices when it's there.
2. Press **Start receiving**. Windows' Wireless Display window opens and waits.
3. On the phone, swipe down from the top and tap **Smart View**, **Screen cast**, **Cast** or **Wireless projection** (the name depends on the phone), and choose your PC's name.
4. Windows asks whether to allow the phone. Allow it only if it's your own phone, and type the PIN if one is shown.

Safety: the PC can only be found for casting while the Wireless Display window is open, and NovaBar closes it when you press **Stop receiving** in Customize and, as safety nets, at the time limit, when you lock the PC and when NovaBar exits. For the most safety, *Open projection settings* and choose to be asked every time and to always require a PIN. NovaBar never changes those settings or installs anything by itself. Works with most Samsung, Xiaomi, OnePlus, Oppo, Motorola and Huawei phones; Google Pixel phones and iPhones can't cast to Windows, and the PC's Wi-Fi must support Miracast.

## Virtual desktops
Windows 11 can have several desktops, each with its own windows (one for work, one for games…). The Windows taskbar's Task View button is the usual way in, and NovaBar hides that taskbar, so the dock has its own **Desktops** widget next to the launcher. There's a number for each desktop, with the one on screen lit in your accent colour; click a number to go there, or **+** for a new one. With more than 6 desktops it shows *‹ 3 / 8 ›*. The dock's app icons are always the apps on the desktop you're on, and the dock, the drawer and the desktop clock stay with you on every desktop.

It uses Windows' own desktops and shortcuts (Win+Ctrl+← / →, Win+Ctrl+D, Win+Ctrl+F4, Win+Tab), so the desktops are the same ones Task View shows. To move a window to another desktop or rename one, use Task View (right-click the widget). Turn the widget off or move it in Customize → Dock layout.

## File converter (double-click with the mouse wheel)
Double-click a file with the mouse wheel in File Explorer, on the desktop or in the desktop drawer, and a wheel of file types pops up right there. Point at a type to see what you'll get, then click it (or roll the mouse wheel to move around and press Enter). The converted file takes the original's place, with the same name and the new extension, and the original goes to the Recycle Bin, so you can always get it back.

| From | To | Done with |
|---|---|---|
| Word, RTF, OpenDocument, text, web page | Word (.docx), PDF, text, RTF, OpenDocument, Word 97, web page | Microsoft Word |
| PDF | Word (.docx), text, RTF, OpenDocument | Microsoft Word (it rebuilds the pages, so the layout may shift a little) |
| Excel, CSV, OpenDocument | Excel (.xlsx), PDF, CSV, Excel 97, OpenDocument | Microsoft Excel |
| PowerPoint, OpenDocument | PowerPoint (.pptx), PDF, PowerPoint 97, OpenDocument | Microsoft PowerPoint |
| PNG, JPEG, BMP, GIF, TIFF, icon (and WebP or HEIC with Windows' image extensions) | PNG, JPEG, PDF, BMP, GIF, TIFF, icon | Windows itself |
| MP4, MKV, MOV, AVI, WebM, WMV… | MP4, MKV, MOV, WebM, AVI, animated GIF, MP3 (sound only) | [ffmpeg](https://ffmpeg.org) (`winget install ffmpeg`) |
| MP3, WAV, M4A, FLAC, OGG… | MP3, WAV, M4A, FLAC, OGG | ffmpeg |

Customize → **File converter** shows which of these your PC can do, and switches the whole feature off.

How it stays safe:
- **Nothing is lost:** the original goes to the Recycle Bin. On a drive without one (some USB sticks), Windows asks before deleting it. NovaBar never overwrites another file: if *report.docx* already exists next to *report.pdf*, it stops and says so. A file that's open in another app isn't touched.
- **Office runs hidden, read-only and with macros off.** It works on a private copy of your file, and an Office window you already had open is never closed. If Office stops answering for 5 minutes, NovaBar ends only the copy of Office it started itself.
- **Everything happens on this PC.** Nothing is uploaded, and the mouse watcher only looks at middle-button presses over File Explorer and the desktop. It never blocks a click, and it reads no keys and no other clicks.

## Claude usage (session and weekly limits)
The widget shows your 5-hour **session** limit (with a countdown to reset) and your **weekly** limit (with the reset day). These are the same numbers Claude Code's `/usage` command shows.
- It uses the login Claude Code already saved on this PC (`%USERPROFILE%\.claude\.credentials.json`). Sign in to Claude Code with your Claude account once and it works.
- The token is only sent to `api.anthropic.com`.
- **It keeps working when Claude Code and Claude Desktop are closed.** The saved login only lasts a few hours. When it runs out, NovaBar asks Claude Code to renew it: it runs `claude mcp get novabar-login-check` with no window. That command sends no prompt, so it costs none of your usage. It connects to nothing and finishes in a second or two. Claude Code does the renewal itself, with its own lock, so NovaBar never writes your login. While it works the widget says "Renewing login…". If a renewal fails, NovaBar tries again at most every 15 minutes, or right away when you click the widget.
  - Claude Code's program is found in `%USERPROFILE%\.local\bin`, on PATH (including npm's `claude.cmd`), or inside the Claude Code extension for VS Code, Cursor or Windsurf.
  - If the login can't be renewed (you signed out, or it was revoked), the widget says **"Signed out · click to sign in"**. Clicking it opens a small window that runs `claude auth login`, which signs you in through your browser. The numbers come back by themselves when you're done.
  - Claude Desktop isn't needed and isn't used. It keeps its own, separate login, which NovaBar can't use.
- It refreshes every minute by default (adjustable), and also right away while you're using Claude Code (at most every 30 seconds). If a refresh fails for a moment, the last numbers stay on screen. Click the widget to refresh now.
- One alert when you pass 80% of the session limit, and one at 75% of the weekly limit. Each shows once per limit period (even if NovaBar restarts) and comes back only after that limit resets.
- The usage service is an unofficial endpoint that Claude Code itself uses. If Anthropic changes it, the widget will show "Usage unavailable".

## Customize
Right-click the launcher and choose **Customize dock…**. Every change applies instantly:
- **Appearance:** background opacity, frosted-glass blur, dock size, corner roundness, accent color.
- **Dock layout:** show, hide and reorder every widget.
- **Pinned apps:** add (.exe or Start-menu shortcut), reorder, remove.
- **Claude usage:** live status and refresh interval.
- **Schedule:** add or remove events.
- **Desktop drawer:** a frosted-glass tray on the left or right edge of the screen with all your desktop icons, grouped (System, Development, Games, Creative, Office, Entertainment, Folders, Documents). Click the arrow tab to slide it out; click it again, press Esc or click anywhere else to slide it back. Drag the tab up/down to move it, or across the screen to switch sides. Type to search (Enter opens the first match), click a group name to fold it, drag an item out to copy or link it somewhere, right-click for Run as administrator / Show in File Explorer / Copy path / Delete. **Delete** moves the item to the Recycle Bin, like pressing Delete in File Explorer, so you can restore it from there (or press Ctrl+Z in File Explorer). It's offered for desktop items, files in a folder you're browsing, and downloads; a favorite that lives elsewhere (e.g. in Program Files) can only be removed from favorites. The pin button keeps it open. While it's on, the normal desktop icons are hidden (they come back when NovaBar exits, or with `--restore`). Also in the drawer:
  - **Favorites:** right-click anything → *Add to favorites*, or drag it onto the Favorites section, to pin it to the top. Favorites can be any file, folder or app, not only desktop items.
  - **Your own groups:** *+ New group*, or right-click an icon → *Move to group*. Drag an icon onto a group to move it there. Right-click a group name to rename it (built-in groups too) or delete one of yours (its icons go back to their usual group).
  - **Drop files in:** drop files from anywhere onto the drawer, or onto the closed tab (it slides open), to put them on your desktop. They sort themselves into the right group; drop onto one of your own groups to put them there. Files are copied; apps and folders get a shortcut instead; hold **Shift** to move. Uses Windows' own copy engine, so you get the progress window and Ctrl+Z in File Explorer.
  - **Folder peek:** click a folder (or a shortcut to one) to browse it inside the drawer. Back arrow, Backspace or the mouse back button go back; drop files there to copy them into that folder.
  - **Recent downloads:** your latest 6 files from Downloads, with how long ago and how big. Click to open, drag out, or right-click → *Move to Desktop*.
  - **Naming new items:** while the desktop icons are hidden, Windows can't show the name box after *New → Folder* (or any other New item), so NovaBar shows its own: the item's icon with its name ready to type over. **Enter** saves, **Esc** keeps the default name, clicking elsewhere saves what you typed. Then the icon pops and arcs into the drawer, and the drawer tab flashes as it catches it.
  - **Quick notes:** a small notepad at the bottom, saved automatically (to `%APPDATA%\NovaBar\notes.txt`).
- **Desktop icons:** see which group each desktop icon belongs to, then **Tidy desktop now** to line them up in neat columns (System, Development, Games, Creative, Office, Entertainment, Internet, Other apps, Folders, Documents). Icons are only repositioned, never moved into folders, renamed or deleted. **Undo** restores the layout you had before your first tidy. Options: line up on the right side, and keep it tidy automatically when icons are added. Also in the dock's right-click menu.
- **Screen mirroring:** show this PC's screen on your phone by scanning a QR code, or an Android phone's screen on this PC (see *Screen mirroring* above).
- **File converter:** double-click a file with the mouse wheel to turn it into another type (see *File converter* above), or switch it off.
- **Behavior:** hide the Windows taskbar, reserve screen space, smart alerts, 24-hour clock, start with Windows, weather.

Everything is stored in `%APPDATA%\NovaBar\config.json`. You can still edit that file by hand; changes apply when you save.

```json
"pinned": [ { "path": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe" } ],
"events": [
  { "title": "Calculus lecture", "time": "3:10 PM", "days": ["Mon", "Wed"] },
  { "title": "Dentist", "time": "09:30", "date": "2026-12-15" }
],
"latitude": 40.71, "longitude": -74.0,     // optional: weather in the clock (open-meteo.com)
"temperatureUnit": "celsius"
```
`days` also accepts `"weekdays"` and `"weekends"`.

## Command line
- `NovaBar.exe --customize`: open the Customize window. This is what the Desktop and Start menu icons do.
- `NovaBar.exe --install` / `--uninstall`: install or remove NovaBar.
- `NovaBar.exe --exit`: close the running dock cleanly.
- `NovaBar.exe --tidy-desktop` / `--undo-desktop`: tidy the desktop icons, or put them back.
- `NovaBar.exe --restore`: bring the Windows taskbar back if NovaBar was killed instead of exited.
- `NovaBar.exe --safe`: run without hiding the Windows taskbar or reserving screen space.
- `NovaBar.exe --no-network`: no Claude usage or weather requests.
- `NovaBar.exe --claude-renew-check out.txt`: run the Claude login renewal once and write which `claude` was used and what happened. It doesn't read your usage.

## Why it uses so little RAM and storage
- Native WPF/.NET app with no Electron and no bundled browser: a single **2.4 MB** `NovaBar.exe`.
- *Now playing* talks to Windows' media controls directly over COM, instead of bundling and loading the 24 MB Windows SDK projection (which used to make the exe 25 MB).
- Dates and numbers use Windows' own language support (NLS), so .NET doesn't load its separate ICU globalization library.
- Software rendering, so no Direct3D device is created. The frosted-glass blur is drawn by Windows itself (DWM), not by NovaBar.
- The Customize window is only created when opened, and its memory is returned when it closes.
- ReadyToRun precompiled code, so very little JIT memory is needed.
- Workstation GC with no background thread, set to conserve memory.
- Event-driven window tracking (WinEvent hooks) instead of heavy polling. CPU and RAM come from kernel calls, not WMI or performance counters.
- Unused memory is returned to the OS a few seconds after startup, a few seconds after the drawer or Customize window closes, and every 5 minutes.
- It hides itself while a fullscreen app (game or video) is in front.

- **Efficiency mode** (Windows 11's green leaf in Task Manager), below-normal priority and low memory priority: NovaBar always yields to your games and apps, and if they need RAM, NovaBar's memory is reclaimed first. You can turn this off in Customize → Behavior.
- **Fully asleep while the screen is off or the PC is locked:** no timers run.
- While a fullscreen game or video is in front, all UI work stops.
- The CPU and RAM meters update every second; everything else wakes up every 2 seconds or less often. Window previews are DWM thumbnails, drawn by Windows itself, so they cost NovaBar no image memory. Window tracking reacts only to real app windows (not tooltips or menus), and Bluetooth is re-checked only when a device is plugged in or removed.
- The dock is redrawn only when a value you can see actually changes.
- Icons of apps that are no longer on the dock are dropped, so memory stays flat over days of uptime.

Measured at idle: **about 0.2% of a single CPU core** and **about 6 MB in Task Manager** (about 10–18 MB total working set, mostly shared Windows code).

**Now playing** uses Windows' media controls, the same source as the media card in Windows' volume flyout. It works with Spotify, YouTube and other sites in Chrome, Edge or Firefox, and most music and video players. The widget hides itself when nothing is playing.

## Build
```
cd NovaBar
dotnet publish -c Release -o ..\dist
```
