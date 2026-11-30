param(
    [Parameter(Mandatory)] [string] $Before,
    [Parameter(Mandatory)] [string] $After,
    [Parameter(Mandatory)] [string] $OutputPrefix,
    [string] $Fingerprint = 'c89537d451dd1c7f',
    [ValidateRange(0, 63)] [int] $Cpu = 30,
    [ValidateSet('BeforeFirst', 'AfterFirst', 'Alternating')] [string] $Order = 'Alternating'
)

$ErrorActionPreference = 'Stop'
$header = 'run,ms/tick,mob_phase_ms/tick,mob_phase_pct,search_ms/tick,searches/s,searches/tick,' +
    'bytes/tick,search_bytes/tick,gc0,gc1,gc2,reached_pct,fingerprint'
$samples = @{
    before = [Collections.Generic.List[string]]::new()
    after = [Collections.Generic.List[string]]::new()
}

# Every process runs the unchanged 400/2000-tick scenario once. Alternate pair order to counter order bias.
for ($pair = 1; $pair -le 7; $pair++) {
    $variants = @('before', 'after')
    if ($Order -eq 'AfterFirst' -or ($Order -eq 'Alternating' -and $pair % 2 -eq 0)) {
        $variants = @('after', 'before')
    }

    foreach ($variant in $variants) {
        $assembly = $Before
        if ($variant -eq 'after') {
            $assembly = $After
        }

        $output = & dotnet $assembly --cpu $Cpu --runs 1
        if ($LASTEXITCODE -ne 0) {
            throw "Pair $pair $variant exited $LASTEXITCODE"
        }

        $row = @($output | Where-Object { $_ -match '^1,' })
        if ($row.Count -ne 1) {
            throw "Pair $pair $variant did not produce one sample"
        }

        $columns = $row[0].Split(',')
        if ($columns[13] -ne $Fingerprint -or $columns[6] -ne '21.8405') {
            throw "Pair $pair $variant changed the fingerprint or search count: $($row[0])"
        }

        $samples[$variant].Add(($row[0] -replace '^1,', "$pair,"))
        Write-Output "$variant,$pair,$($row[0])"
    }
}

$names = 'ms/tick', 'mob_phase_ms/tick', 'mob_phase_pct', 'search_ms/tick', 'searches/s',
    'searches/tick', 'bytes/tick', 'search_bytes/tick', 'gc0/run', 'gc1/run', 'gc2/run'
foreach ($variant in 'before', 'after') {
    $lines = [Collections.Generic.List[string]]::new()
    $lines.Add("Seven before/after pairs; CPU $Cpu; order=$Order; each process: --runs 1 --ticks 2000 --warmup 400")
    $lines.Add($header)
    $lines.AddRange($samples[$variant])
    $lines.Add('metric,mean,sample_sd,min,max')
    for ($column = 1; $column -le 11; $column++) {
        $values = @($samples[$variant] | ForEach-Object {
            [double]::Parse($_.Split(',')[$column], [Globalization.CultureInfo]::InvariantCulture)
        })
        $mean = ($values | Measure-Object -Average).Average
        $sumSquares = ($values | ForEach-Object { ($_ - $mean) * ($_ - $mean) } | Measure-Object -Sum).Sum
        $sd = [Math]::Sqrt($sumSquares / 6)
        $min = ($values | Measure-Object -Minimum).Minimum
        $max = ($values | Measure-Object -Maximum).Maximum
        $summary = [string]::Format([Globalization.CultureInfo]::InvariantCulture,
            '{0},{1:F4},{2:F4},{3:F4},{4:F4}', $names[$column - 1], $mean, $sd, $min, $max)
        $lines.Add($summary)
    }

    $lines | Set-Content -LiteralPath "$OutputPrefix-$variant.txt"
}
