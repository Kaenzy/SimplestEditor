<div align="center">

<img src="docs/banner.png" alt="SimplestEditor" width="100%">

<br><br>

[![Download](https://img.shields.io/github/v/release/Kaenzy/SimplestEditor?style=for-the-badge&label=Download&color=2DD4BF&labelColor=15171D)](https://github.com/Kaenzy/SimplestEditor/releases/latest)
![Windows](https://img.shields.io/badge/Windows-10_·_11-2DD4BF?style=for-the-badge&labelColor=15171D)
![Size](https://img.shields.io/badge/Size-75_MB-2DD4BF?style=for-the-badge&labelColor=15171D)
[![License](https://img.shields.io/badge/License-MIT--0-2DD4BF?style=for-the-badge&labelColor=15171D)](LICENSE)

<br>

<img src="docs/editor.png" alt="The editor" width="90%">

</div>

Maybe the simplest video editor you'll ever use. Only the basics, nothing in the way.

## Install

1. Get `SimplestEditor-Setup.exe` from [Releases](https://github.com/Kaenzy/SimplestEditor/releases/latest)
2. Run it. If Windows warns you, press **More info**, then **Run anyway** (the installer isn't signed)
3. Drop a video in and start cutting

## What it does

**Cut** · split, trim and move clips<br>
**Stack** · as many video, image and music tracks as you want<br>
**Crop** · drag the edges of any video or photo<br>
**Export** · MP4, MOV, MKV, WebM, GIF, MP3, WAV

Opens most video, image and audio formats. Your work saves by itself.

## Privacy

No telemetry, no account, no ads. The app sends nothing, your files stay on your PC.

<sub>The interface runs on Microsoft WebView2, which is part of Windows and follows your Windows privacy settings.</sub>

## Shortcuts

| Key | |
| --- | --- |
| `Space` | play or pause |
| `S` | cut |
| `C` | crop |
| `Del` | delete |
| `Shift` `Del` | delete and close the gap |
| `Ctrl` `Z` / `Ctrl` `Y` | undo / redo |

## Build it yourself

Needs the [.NET SDK](https://dotnet.microsoft.com/download) and [FFmpeg](https://www.gyan.dev/ffmpeg/builds/).

```powershell
git clone https://github.com/Kaenzy/SimplestEditor.git
cd SimplestEditor
.\build.ps1 -FFmpeg "C:\path\to\ffmpeg\bin"
```

Then open `app\SimplestEditor.exe`. For an installer, compile `installer.iss` with [Inno Setup](https://jrsoftware.org/isinfo.php).

## License

Free to use, change and share. FFmpeg has [its own license](https://ffmpeg.org/legal.html).
