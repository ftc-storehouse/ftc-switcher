param(
    [string]$Output = 'artifacts',
    [string]$Ffmpeg = 'ffmpeg',
    [switch]$Video
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $project = 'tests/FtcSwitcher.Tests/FtcSwitcher.Tests.csproj'
    dotnet build $project -c Release -v:q
    if ($LASTEXITCODE) { throw 'Release build failed.' }
    $runner = Join-Path $root 'tests/FtcSwitcher.Tests/bin/Release/net10.0-windows/FtcSwitcher.Tests.exe'
    & $runner --test-performance
    if ($LASTEXITCODE) { throw 'Playback tests failed.' }
    & $runner --render-v5-proof (Join-Path $Output 'proof') all gif
    if ($LASTEXITCODE) { throw 'Image proof failed.' }
    if ($Video) {
        $film = Join-Path $Output 'film'
        & $runner --render-v5-proof $film video
        if ($LASTEXITCODE) { throw 'Frame render failed.' }
        foreach ($name in 'dawn','combo') {
            $target = Join-Path $Output "$name.mp4"
            & $Ffmpeg -v error -y -framerate 30 -i (Join-Path $film "$name-%03d.png") -i (Join-Path $film "$name.wav") -c:v libx264 -crf 15 -pix_fmt yuv420p -c:a aac -b:a 192k -movflags +faststart -shortest $target
            if ($LASTEXITCODE) { throw "Encode failed for $name" }
            & $Ffmpeg -v error -i $target -f null -
            if ($LASTEXITCODE) { throw "Decode failed for $name" }
        }
    }
} finally { Pop-Location }
