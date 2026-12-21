# Downloads the gyan.dev FFmpeg "essentials" build and puts ffmpeg.exe and ffprobe.exe
# in .\ffmpeg\, where the project embeds them. Run once before building:
#   powershell -ExecutionPolicy Bypass -File tools\get-ffmpeg.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dest = Join-Path $root 'ffmpeg'
$url  = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
$tmp  = Join-Path ([IO.Path]::GetTempPath()) ("ffmpeg-" + [guid]::NewGuid())
New-Item -ItemType Directory -Force $tmp, $dest | Out-Null
try {
    $zip = Join-Path $tmp 'ffmpeg.zip'
    Write-Host "Downloading $url ..."
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest $url -OutFile $zip -UseBasicParsing
    Expand-Archive $zip -DestinationPath $tmp
    foreach ($exe in 'ffmpeg.exe', 'ffprobe.exe') {
        $src = Get-ChildItem $tmp -Recurse -Filter $exe | Select-Object -First 1
        if (-not $src) { throw "$exe not found in the download." }
        Copy-Item $src.FullName (Join-Path $dest $exe) -Force
    }
    Write-Host "Done: ffmpeg.exe and ffprobe.exe are in $dest"
} finally {
    Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
