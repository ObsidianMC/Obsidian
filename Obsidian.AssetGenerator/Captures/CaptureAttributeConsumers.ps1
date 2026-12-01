param(
    [string] $Cache = "$env:LOCALAPPDATA/Obsidian/vanilla/26.3",
    [string] $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/attribute_consumers.json",
    [string] $Kind
)
$ErrorActionPreference = 'Stop'
$jar = (Resolve-Path -LiteralPath (Join-Path $Cache 'versions/26.3/server-26.3.jar')).Path
$fixturePath = (Resolve-Path -LiteralPath $Fixture).Path
$source = Join-Path $PSScriptRoot 'AttributeConsumerFixtures.java'
$scratch = Join-Path ([IO.Path]::GetTempPath()) ("obsidian-attribute-capture-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$classpath = (@($jar) + @(Get-ChildItem -LiteralPath (Join-Path $Cache 'libraries') -Recurse -Filter '*.jar' |
    Select-Object -ExpandProperty FullName)) -join [IO.Path]::PathSeparator
$hash = (Get-FileHash -LiteralPath $jar -Algorithm SHA256).Hash
$captureArgs = @($fixturePath, $hash)
if ($Kind) {
    $captureArgs += $Kind
}
$completed = $false
try {
    Push-Location $scratch
    try {
        & java '--add-opens=java.base/java.lang=ALL-UNNAMED' -Xmx1G -cp $classpath $source @captureArgs
        if ($LASTEXITCODE -ne 0) { throw "capture exited $LASTEXITCODE" }
        $completed = $true
    }
    finally {
        Pop-Location
    }
}
finally {
    if ($completed) {
        $resolved = (Resolve-Path -LiteralPath $scratch).Path
        if ($resolved -ne [IO.Path]::GetFullPath($scratch) -or
            [IO.Path]::GetFileName($resolved) -notlike 'obsidian-attribute-capture-*') {
            throw "Unexpected capture cleanup path: $resolved"
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    else {
        Write-Host "Failed capture scratch: $scratch"
    }
}
