[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Before,
    [string]$After = 'release\Avalonia-AOT-preview.32\ADesktop48.exe',
    [ValidateRange(3,30)][int]$Count = 5
)
$ErrorActionPreference = 'Stop'
$priorTemp = $env:TEMP
$priorTmp = $env:TMP
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $targets=[ordered]@{Before=(Resolve-Path -LiteralPath $Before).Path; After=(Resolve-Path -LiteralPath $After).Path}
    $out=(New-Item -ItemType Directory -Path ".build\avalonia-navigation-$([guid]::NewGuid().ToString('N'))").FullName
    $rooms = [System.Collections.Generic.List[object]]::new()
    $records=foreach($i in 0..$Count) {
        $order=@($targets.Keys)
        if ($i%2 -eq 1) { [array]::Reverse($order) }
        foreach($key in $order) {
            $env:TEMP=(New-Item -ItemType Directory -Path (Join-Path $out "$key-$i")).FullName
            $env:TMP=$env:TEMP
            $p=Start-Process -FilePath $targets[$key] -ArgumentList '--check-ui' -WindowStyle Hidden -PassThru
            if(!$p.WaitForExit(45000) -or $p.ExitCode -ne 0){ throw "UI checks failed for $key, PID $($p.Id)" }
            $log=Get-Content -LiteralPath "$env:TEMP\Desktop48-ui-$($p.Id)\checks.txt"
            $line=($log | Where-Object {$_ -match '40 route changes'})
            if ($line -notmatch '(\d+) ms') { throw "Missing navigation data for $($p.Id)" }
            $draw = Join-Path $env:TEMP "Desktop48-ui-$($p.Id)\room-navigation.csv"
            if ($i -ne 0 -and (Test-Path -LiteralPath $draw)) {
                $row = 0
                foreach ($sample in (Import-Csv -LiteralPath $draw)) {
                    $rooms.Add([pscustomobject]@{Build=$key;Run=$i;Step=++$row;Page=$sample.page;LayoutAndDrawMs=$sample.layout_and_draw_ms})
                }
                if ($row -ne 40) { throw "Invalid room navigation timing data for $($p.Id)" }
            }
            if ($i -ne 0) { [pscustomobject]@{ Build=$key; Run=$i; Transitions=40; LayoutMs=[int]$Matches[1]; Result=$log[-1] } }
        }
    }
    $records | Export-Csv -Encoding utf8 -LiteralPath (Join-Path $out 'navigation.csv')
    $records | Format-Table -AutoSize
    if ($rooms.Count) {
        $rooms | Export-Csv -Encoding utf8 -LiteralPath (Join-Path $out 'room-draw.csv')
        foreach ($key in $targets.Keys) {
            foreach ($page in 'Both','Rooms','Live') {
                $sorted = @($rooms | Where-Object {$_.Build -eq $key -and ($page -eq 'Both' -or $_.Page -eq $page)} |
                    ForEach-Object { [double]::Parse($_.LayoutAndDrawMs,[cultureinfo]::InvariantCulture) } | Sort-Object)
                if (!$sorted.Count) {continue}
                $mid = [int]($sorted.Count / 2)
                $p95 = [int][Math]::Ceiling(.95 * $sorted.Count) - 1
                Write-Output "$key $page count $($sorted.Count) median $(($sorted[$mid-1]+$sorted[$mid])/2) ms p95 $($sorted[$p95]) ms"
            }
        }
    }
    foreach($key in $targets.Keys) {
        $series = @($records | Where-Object Build -eq $key | Select-Object -ExpandProperty LayoutMs | Sort-Object)
        $mid = [int][Math]::Floor($series.Count/2)
        $median = if ($series.Count % 2) { $series[$mid] } else { ($series[$mid-1] + $series[$mid])/2 }
        Write-Output "$key LayoutMs $median"
    }
    Write-Output $out
}
finally {
    $env:TEMP=$priorTemp
    $env:TMP=$priorTmp
    Pop-Location
}
