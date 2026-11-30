param(
    [string] $Cache = "$env:LOCALAPPDATA/Obsidian/vanilla/26.3",
    [string] $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/mob_wandering.json",
    [string] $Cases = ''
)
$ErrorActionPreference = 'Stop'
$jar = (Resolve-Path -LiteralPath (Join-Path $Cache 'versions/26.3/server-26.3.jar')).Path
$fixturePath = (Resolve-Path -LiteralPath $Fixture).Path
$source = Join-Path $PSScriptRoot 'MobWanderingFixtures.java'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("obsidian-mob-capture-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$classpath = (@($jar) + @(Get-ChildItem -LiteralPath (Join-Path $Cache 'libraries') -Recurse -Filter '*.jar' |
    Select-Object -ExpandProperty FullName)) -join [IO.Path]::PathSeparator
$completed = $false
$hash = (Get-FileHash -LiteralPath $jar -Algorithm SHA256).Hash
try {
    & javac -cp $classpath -d $scratch $source
    if ($LASTEXITCODE -ne 0) { throw "javac exited $LASTEXITCODE" }
    Push-Location $scratch
    try {
        $runtimeClasspath = @($scratch, $classpath) -join [IO.Path]::PathSeparator
        & java '--add-opens=java.base/java.lang=ALL-UNNAMED' -Xmx1G -cp $runtimeClasspath `
            MobWanderingFixtures $fixturePath $hash $Cases
        if ($LASTEXITCODE -ne 0) { throw "capture exited $LASTEXITCODE; scratch: $scratch" }
        $completed = $true
    }
    finally {
        Pop-Location
    }
}
finally {
    if ($completed) {
        $resolvedScratch = [IO.Path]::GetFullPath($scratch)
        $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
        if (!$resolvedScratch.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
            [IO.Path]::GetFileName($resolvedScratch) -notlike 'obsidian-mob-capture-*') {
            throw "Unexpected capture cleanup path: $resolvedScratch"
        }
        Remove-Item -LiteralPath $resolvedScratch -Recurse -Force
    }
    else {
        Write-Host "Failed capture scratch: $scratch"
    }
}
