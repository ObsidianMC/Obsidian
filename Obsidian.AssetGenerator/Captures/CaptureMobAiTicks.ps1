param(
    [string] $Cache = "$env:LOCALAPPDATA/Obsidian/vanilla/26.3",
    [string] $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/mob_ai_ticks.json",
    [switch] $PiglinWeapons,
    [switch] $PiglinItems,
    [switch] $PiglinHunt,
    [switch] $Sniffer,
    [switch] $Breeze,
    [switch] $Warden,
    [switch] $VillagerPoi,
    [switch] $VillagerRest,
    [switch] $VillagerFarm,
    [switch] $VillagerTrade,
    [string] $ScratchRoot = [IO.Path]::GetTempPath()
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
if ($VillagerPoi -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/villager_poi_ticks.json"
}
if ($VillagerRest -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/villager_rest_ticks.json"
}
if ($VillagerFarm -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/villager_farm_ticks.json"
}
if ($VillagerTrade -and !$PSBoundParameters.ContainsKey('Fixture')) {
    $Fixture = "$PSScriptRoot/../../Obsidian.Tests/Assets/villager_trade_ticks.json"
}
$jar = (Resolve-Path -LiteralPath (Join-Path $Cache 'versions/26.3/server-26.3.jar')).Path
$fixturePath = (Resolve-Path -LiteralPath $Fixture).Path
$Sniffer = $Sniffer -or [IO.Path]::GetFileName($fixturePath) -eq 'sniffer_ticks.json'
$Breeze = $Breeze -or [IO.Path]::GetFileName($fixturePath) -eq 'breeze_ticks.json'
$Warden = $Warden -or [IO.Path]::GetFileName($fixturePath) -eq 'warden_ticks.json'
$VillagerPoi = $VillagerPoi -or [IO.Path]::GetFileName($fixturePath) -eq 'villager_poi_ticks.json'
$VillagerRest = $VillagerRest -or [IO.Path]::GetFileName($fixturePath) -eq 'villager_rest_ticks.json'
$VillagerFarm = $VillagerFarm -or [IO.Path]::GetFileName($fixturePath) -eq 'villager_farm_ticks.json'
$VillagerTrade = $VillagerTrade -or [IO.Path]::GetFileName($fixturePath) -eq 'villager_trade_ticks.json'
$source = Join-Path $PSScriptRoot 'MobAiTickFixtures.java'
$agentSource = Join-Path $PSScriptRoot 'PiglinCaptureAgent.java'
$tempRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ScratchRoot)
$tempRoot = [IO.Path]::TrimEndingDirectorySeparator([IO.Directory]::CreateDirectory($tempRoot).FullName)
$scratch = Join-Path $tempRoot ("obsidian-mob-ticks-" + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$classpath = (@($jar) + @(Get-ChildItem -LiteralPath (Join-Path $Cache 'libraries') -Recurse -Filter '*.jar' |
    Select-Object -ExpandProperty FullName)) -join [IO.Path]::PathSeparator
$completed = $false
$hash = (Get-FileHash -LiteralPath $jar -Algorithm SHA256).Hash
try {
    & javac -cp $classpath -d $scratch $source $agentSource
    if ($LASTEXITCODE -ne 0) { throw "javac exited $LASTEXITCODE" }
    Push-Location -LiteralPath $scratch
    try {
        $runtimeClasspath = @($scratch, $classpath) -join [IO.Path]::PathSeparator
        $agentArgs = @()
        if ($PiglinWeapons -or $PiglinItems -or $PiglinHunt -or $Sniffer -or $Breeze -or $Warden -or
            $VillagerPoi -or $VillagerRest -or $VillagerFarm -or $VillagerTrade) {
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
        $resolvedScratch = Get-Item -LiteralPath $scratch
        if ($resolvedScratch.Parent.FullName -ne $tempRoot -or
            $resolvedScratch.Name -notlike 'obsidian-mob-ticks-*' -or
            $resolvedScratch.LinkType) {
            throw "Unexpected capture cleanup path: $($resolvedScratch.FullName)"
        }
        Remove-Item -LiteralPath $resolvedScratch.FullName -Recurse -Force
    }
    else {
        Write-Host "Failed capture scratch: $scratch"
    }
}
