# Builds the complete, self-contained app folder. Usage: .\build.ps1 [-FFmpeg <folder with ffmpeg.exe and ffprobe.exe>]
param([string]$FFmpeg = 'C:\ProgramData\chocolatey\lib\ffmpeg\tools\ffmpeg\bin')
$ErrorActionPreference = 'Stop'
$app = Join-Path $PSScriptRoot 'app'
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
dotnet publish "$PSScriptRoot\src\SimplestEditor.csproj" -c Release -o $app -v q
if ($LASTEXITCODE) { throw 'Build failed' }
Remove-Item "$app\runtimes" -Recurse -Force
Remove-Item "$app\Microsoft.Web.WebView2.Wpf.dll"
Copy-Item "$FFmpeg\ffmpeg.exe", "$FFmpeg\ffprobe.exe" $app
Copy-Item "$FFmpeg\..\LICENSE" "$app\FFmpeg-LICENSE.txt"
Set-Content "$app\FFmpeg-NOTICE.txt" "SimplestEditor uses FFmpeg (GPL v3, see FFmpeg-LICENSE.txt), built by gyan.dev. Source code: https://ffmpeg.org/download.html and https://www.gyan.dev/ffmpeg/builds/"
# Windows' own transparent program compression: 204 MB of FFmpeg takes 73 MB on disk.
compact.exe /c /exe:lzx "$app\*.exe" "$app\*.dll" | Out-Null
Remove-Item "$PSScriptRoot\src\bin", "$PSScriptRoot\src\obj" -Recurse -Force
