# Runs only these collision-notification probes against the cached 26.3 jar in a disposable server world.
# The fixture records the loaded server jar's SHA-256 and all fixed geometry/timing inputs.
param(
    [string]$Cache = "$env:LOCALAPPDATA/Obsidian/vanilla/26.3",
    [string]$Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/collision_notification.json"
)

$ErrorActionPreference = 'Stop'
$fixturePath = (Resolve-Path -LiteralPath $Fixture).Path
$probePath = Join-Path $PSScriptRoot 'CollisionNotificationFixtures.java'
$serverJar = (Resolve-Path -LiteralPath (Join-Path $Cache 'versions/26.3/server-26.3.jar')).Path
$libraries = Get-ChildItem -LiteralPath (Join-Path $Cache 'libraries') -Recurse -Filter '*.jar'
$classPath = (@($serverJar) + @($libraries.FullName)) -join [IO.Path]::PathSeparator
$scratchPath = Join-Path ([IO.Path]::GetTempPath()) "obsidian-collision-notification-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $scratchPath | Out-Null
Push-Location -LiteralPath $scratchPath
try {
    & java --add-opens java.base/java.lang=ALL-UNNAMED -cp $classPath $probePath $fixturePath
    if ($LASTEXITCODE -ne 0) {
        throw "Collision notification capture failed with exit code $LASTEXITCODE. Scratch: $scratchPath"
    }
}
finally {
    Pop-Location
}
