# Dynamic Island PC

A Dynamic Island for Windows: a small floating pill that shows what is playing, the time, the weather and the battery, keeps your files, copies, reminders and timer at hand, and opens into a panel with everyday tools. The interface is in Brazilian Portuguese.

![Dynamic Island](docs/screenshot.png)

## Download

1. Download [`DynamicIsland.zip`](DynamicIsland.zip) and extract it.
2. Run `DynamicIsland.exe`.

Requires Windows 10 (2004 or later) or 11, 64-bit, and the [.NET 6 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/6.0).

## How to use

- **Double-click** the island, or press **Ctrl+Alt+Space**, to open and close it. **Esc** also closes it.
- **Drag** it anywhere. Near an edge it opens towards the free side and stays inside the monitor.
- **Mouse wheel** over the island changes the volume.
- **Drop files** on the island to keep them there, then drag them out to another app.
- **Click the clock** in the open island for the timer.
- With the island open: **Ctrl+Left / Ctrl+Right** for previous/next track, **Ctrl+P** to play or pause.

## Tabs

| Tab | What it does |
| --- | --- |
| Mídia | Controls the current player, seek, volume and mute, music search with previews |
| Aura | AI chat, plus instant offline math |
| Buscar | Finds files and apps, including Microsoft Store apps |
| Atalhos | App shortcuts. Right-click or Delete removes one |
| Arquivos | File tray: drop files, drag them out later, one or all. Converts documents and images |
| Copiados | Last 30 copied texts, links, images and files. Click to copy again |
| Agenda | Reminders in plain Portuguese ("amanhã 9h dentista"), notes, and your calendar from an iCal link |
| Traduzir | Select text on the screen to read and translate it |
| Sistema | Weather, CPU, memory, battery, screen recording to MP4, quick actions (screenshot, light/dark theme, lock, sleep) and settings |
| Clock | Timer with focus and break presets, shown on the closed island |

## Settings

Open **Sistema > Ajustes** to turn each feature and tab on or off. Whatever is off takes no space.

- Windows notifications on the island, with a queue. Click one to open its app. Phone Link notifications are off by default.
- Sound for the timer and reminders, off by default.
- Orange and green dots while an app uses the microphone or the camera.
- Next appointment, one hour before it starts.
- Follow the mouse between monitors.
- Synced lyrics from [LRCLIB](https://lrclib.net), off by default.

## Play on Spotify with one click

Without setup, a song in the search opens Spotify. With **Spotify Premium** it can start right away, in the background:

1. In the [Spotify dashboard](https://developer.spotify.com/dashboard), create an app. Tick **Web API** and add the redirect URI `http://127.0.0.1:8000/callback`.
2. Copy its **Client ID** into **Sistema > Ajustes > Spotify** and press **Conectar**. No client secret is needed.
3. Approve the login in the browser. The login is kept encrypted on your PC.

## Good to know

- The calendar link, reminders and notes stay on your PC. Notifications are shown and not stored.
- The AI uses a free service that allows about one answer every 45 seconds. The app waits and retries by itself.
- The file tray only keeps paths. Your files stay where they are.
- Copy history stays in memory, is never saved or sent, and skips copies that password managers mark as private. It can be turned off.
- The island hides while a game or video is in full screen on the same monitor. Alerts show charger, low battery and Bluetooth changes.
- Screen recordings have no sound. They are saved in `Videos\Dynamic Island`.
- AI questions, text to translate, music searches, the weather city and, with lyrics on, the song title and artist are sent to online services. A simple click in the translator, without selecting an area, translates the whole screen.

## Build

```
dotnet build DynamicIslandPC.csproj -c Release
dotnet run --project Testes/Testes.csproj
```

Changes are listed in [CORRECOES.md](CORRECOES.md) (Portuguese).
