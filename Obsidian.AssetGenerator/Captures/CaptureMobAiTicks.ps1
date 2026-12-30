param(
    [string] $Cache = "$env:LOCALAPPDATA/Obsidian/vanilla/26.3",
    [string] $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/mob_ai_ticks.json",
    [switch] $PiglinWeapons,
    [switch] $PiglinItems,
    [switch] $PiglinHunt,
    [switch] $Sniffer,
    [switch] $Breeze,
    [switch] $Warden
)
$ErrorActionPreference = 'Stop'
if ($PiglinItems -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/piglin_item_ticks.json"
}
if ($PiglinHunt -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/piglin_hunt_ticks.json"
}
if ($Breeze -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/breeze_ticks.json"
}
if ($Warden -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/warden_ticks.json"
}
$jar = (Resolve-Path -LiteralPath (Join-Path $Cache 'versions/26.3/server-26.3.jar')).Path
$fixturePath = (Resolve-Path -LiteralPath $Fixture).Path
$Sniffer = $Sniffer -or [IO.Path]::GetFileName($fixturePath) -eq 'sniffer_ticks.json'
$Breeze = $Breeze -or [IO.Path]::GetFileName($fixturePath) -eq 'breeze_ticks.json'
$Warden = $Warden -or [IO.Path]::GetFileName($fixturePath) -eq 'warden_ticks.json'
$source = Join-Path $PSScriptRoot 'MobAiTickFixtures.java'
$agentSource = Join-Path $PSScriptRoot 'PiglinCaptureAgent.java'
$tempRoot = [IO.Path]::GetTempPath()
if ($Warden) {
    $tempRoot = Join-Path $tempRoot 'obsidian-agents/warden'
    New-Item -ItemType Directory -Force -Path $tempRoot | Out-Null
}
$scratch = Join-Path $tempRoot ("obsidian-mob-ticks-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$classpath = (@($jar) + @(Get-ChildItem -LiteralPath (Join-Path $Cache 'libraries') -Recurse -Filter '*.jar' |
    Select-Object -ExpandProperty FullName)) -join [IO.Path]::PathSeparator
$completed = $false
$hash = (Get-FileHash -LiteralPath $jar -Algorithm SHA256).Hash
try {
    & javac -cp $classpath -d $scratch $source $agentSource
    if ($LASTEXITCODE -ne 0) { throw "javac exited $LASTEXITCODE" }
    Push-Location $scratch
    try {
        $runtimeClasspath = @($scratch, $classpath) -join [IO.Path]::PathSeparator
        $agentArgs = @()
        if ($Warden) {
            $agentArgs += "-Djava.io.tmpdir=$scratch"
        }
        if ($PiglinWeapons -or $PiglinItems -or $PiglinHunt -or $Sniffer -or $Breeze -or $Warden) {
            $manifest = Join-Path $scratch 'agent.mf'
            $agentJar = Join-Path $scratch 'piglin-agent.jar'
            Set-Content -LiteralPath $manifest -Value 'Premain-Class: PiglinCaptureAgent' -Encoding ascii
            & jar --create --file $agentJar --manifest $manifest -C $scratch PiglinCaptureAgent.class
            if ($LASTEXITCODE -ne 0) { throw "jar exited $LASTEXITCODE" }
            $agentArgs += "-javaagent:$agentJar"
        }
        & java @agentArgs '--add-opens=java.base/java.lang=ALL-UNNAMED' '--add-opens=java.base/java.util=ALL-UNNAMED' `
            -Xmx1G -cp $runtimeClasspath `
            MobAiTickFixtures $fixturePath $hash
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
        $resolvedTempRoot = [IO.Path]::GetFullPath($tempRoot)
        if ([IO.Path]::GetDirectoryName($resolvedScratch) -ne $resolvedTempRoot.TrimEnd('/', '\') -or
            [IO.Path]::GetFileName($resolvedScratch) -notlike 'obsidian-mob-ticks-*') {
            throw "Unexpected capture cleanup path: $resolvedScratch"
        }
        Remove-Item -LiteralPath $resolvedScratch -Recurse -Force
    }
    else {
        Write-Host "Failed capture scratch: $scratch"
    }
}
