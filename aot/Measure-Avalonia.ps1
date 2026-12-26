[CmdletBinding(DefaultParameterSetName='Versions')]
param(
    [ValidateRange(3,30)][int]$Count = 7,
    [Parameter(Mandatory,ParameterSetName='Versions')][string]$Before,
    [Parameter(ParameterSetName='Versions')][switch]$Profiles,
    [string]$After = 'release\Avalonia-AOT-preview.32\ADesktop48.exe'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$previousTemp = $env:TEMP
$previousTmp = $env:TMP
$results = [System.Collections.Generic.List[object]]::new()
Push-Location $root
try {
    $metrics = @('RenderMs','WorkingSetMiB','PrivateMiB')
    if ($Profiles) {
        $metrics += @('IdleDecodedMiB', 'PostWorkingSetMiB', 'PostPrivateMiB')
    }
    $targets = [ordered]@{
        Before = (Resolve-Path -LiteralPath $Before).Path
        After = (Resolve-Path -LiteralPath $After).Path
    }
    $out = (New-Item -ItemType Directory -Force -Path ".build\avalonia-bench-$([guid]::NewGuid().ToString('N'))").FullName
    $env:TEMP = $out
    $env:TMP = $out
    for ($i=0; $i -le $Count; $i++) {
        $order = @($targets.Keys)
        if ($i % 2 -eq 1) { [array]::Reverse($order) }
        foreach ($name in $order) {
            $probe = if ($Profiles) {'--measure-profile'} else {'--measure-startup'}
            $process = Start-Process -FilePath $targets[$name] -ArgumentList $probe -WindowStyle Hidden -PassThru
            if (!$process.WaitForExit(45000) -or $process.ExitCode -ne 0) { throw "Render failed for $name, PID $($process.Id)" }
            $run = Join-Path $out "Desktop48-probe-$($process.Id)"
            $stats = (Get-Content -LiteralPath (Join-Path $run 'stats.csv') -Raw).Trim().Split(',')
            if ($i -eq 0) { continue }
            if ($stats.Count -ne $metrics.Count) { throw "Invalid result from $probe" }
            $record = [ordered]@{ Build = $name; Run = $i }
            for ($j=0; $j -lt $metrics.Count; $j++) {
                $record[$metrics[$j]] = [double]::Parse($stats[$j], [cultureinfo]::InvariantCulture)
            }
            if ($Profiles) {
                $record.BackgroundIdleMiB = $null
                $background = Join-Path $run 'background.csv'
                if (Test-Path -LiteralPath $background) {
                    $record.BackgroundIdleMiB = [double]::Parse((Get-Content -LiteralPath $background -Raw), [cultureinfo]::InvariantCulture)
                }
            }
            $results.Add([pscustomobject]$record)
            if ($i -eq $Count) { Copy-Item -LiteralPath (Join-Path $run 'render.png') -Destination (Join-Path $out "$name.png") }
        }
    }
    $results | Export-Csv -LiteralPath (Join-Path $out 'runs.csv') -Encoding utf8
    $results | Format-Table -AutoSize
    foreach ($name in $targets.Keys) {
        $set = @($results | Where-Object Build -eq $name)
        foreach ($key in $metrics) {
            $series = @($set.$key | Sort-Object)
            $mid = [int][Math]::Floor($series.Count/2)
            $median = if ($series.Count % 2) { $series[$mid] } else { ($series[$mid-1] + $series[$mid])/2 }
            Write-Output "$name $key $median"
        }
    }
    Write-Output $out
}
finally {
    $env:TEMP=$previousTemp
    $env:TMP=$previousTmp
    Pop-Location
}
