<div align="center">

<img src="docs/banner.png" alt="SimplestEditor" width="100%">

<br><br>

![Windows](https://img.shields.io/badge/Windows-10_·_11-2DD4BF?style=for-the-badge&labelColor=15171D)
![Size](https://img.shields.io/badge/Size-75_MB-2DD4BF?style=for-the-badge&labelColor=15171D)
[![License](https://img.shields.io/badge/License-MIT--0-2DD4BF?style=for-the-badge&labelColor=15171D)](LICENSE)

<br>

<img src="docs/editor.png" alt="The editor" width="90%">

</div>

## What it does

**Cut** · split, trim and move clips<br>
**Stack** · as many video, image and music tracks as you want<br>
**Crop** · drag the edges of any video or photo<br>
**Export** · MP4, MOV, MKV, WebM, GIF, MP3, WAV

Opens most video, image and audio formats. Your work saves by itself.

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
