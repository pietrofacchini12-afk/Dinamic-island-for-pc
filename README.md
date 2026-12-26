# Dynamic Island PC

A Dynamic Island for Windows: a small floating pill that shows what is playing, the time, the weather and the battery, and opens into a panel with everyday tools. The interface is in Brazilian Portuguese.

![Dynamic Island](docs/screenshot.png)

## Download

1. Download [`DynamicIsland.zip`](DynamicIsland.zip) and extract it.
2. Run `DynamicIsland.exe`.

Requires Windows 10 (2004 or later) or 11, 64-bit, and the [.NET 6 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/6.0).

## How to use

- **Double-click** the island, or press **Ctrl+Alt+Space**, to open and close it. **Esc** also closes it.
- **Drag** it anywhere. Near an edge it opens towards the free side and stays inside the monitor.
- **Mouse wheel** over the island changes the volume.
- With the island open: **Ctrl+Left / Ctrl+Right** for previous/next track, **Ctrl+P** to play or pause.

## Tabs

| Tab | What it does |
| --- | --- |
| Mídia | Controls the current player, seek, volume and mute, music search with previews |
| Aura | AI chat, plus instant offline math |
| Buscar | Finds files and apps, including Microsoft Store apps |
| Atalhos | App shortcuts. Right-click or Delete removes one |
| Traduzir | Select text on the screen to read and translate it |
| Converter | Converts documents and images. Drag a file onto the island |
| Sistema | Weather, CPU, memory, battery, screen recording to MP4, start with Windows |

## Good to know

- The AI uses a free service that allows about one answer every 45 seconds. The app waits and retries by itself.
- Screen recordings have no sound. They are saved in `Videos\Dynamic Island`.
- AI questions, text to translate, music searches and the weather city are sent to online services. A simple click in the translator, without selecting an area, translates the whole screen.

## Build

```
dotnet build DynamicIslandPC.csproj -c Release
dotnet run --project Testes/Testes.csproj
```

Changes are listed in [CORRECOES.md](CORRECOES.md) (Portuguese).
