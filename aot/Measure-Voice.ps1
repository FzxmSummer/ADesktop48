#requires -Version 7.0
[CmdletBinding()]
param([string]$Program='release\Avalonia-AOT-preview.32\ADesktop48.exe')
$ErrorActionPreference='Stop'
function Get-VoiceProcesses([uint32]$RootId, [System.Collections.Generic.HashSet[uint32]]$Known) {
    # Keep parent IDs after exit so children observed during shutdown still count.
    $processes=Get-CimInstance -Query "SELECT Name,ProcessId,ParentProcessId,PrivatePageCount FROM Win32_Process WHERE Name='Desktop48.Voice.exe' OR Name='msedgewebview2.exe'"
    do {
        $added=$false
        foreach ($p in $processes) {
            if (($p.ParentProcessId -eq $RootId -or $Known.Contains($p.ParentProcessId)) -and
                $Known.Add($p.ProcessId)) { $added=$true }
        }
    } while ($added)
    $processes | Where-Object { $Known.Contains($_.ProcessId) }
}
$previousTemp=$env:TEMP
$previousTmp=$env:TMP
$run=$null
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $app=(Resolve-Path -LiteralPath $Program).Path
    $env:TEMP=(New-Item -ItemType Directory -Path ".build\voice-measure-$([guid]::NewGuid().ToString('N'))").FullName
    $env:TMP=$env:TEMP
    $run=Start-Process -FilePath $app -ArgumentList '--check-audio' -WindowStyle Hidden -PassThru
    $watch=[Diagnostics.Stopwatch]::StartNew()
    $folder=Join-Path $env:TEMP "Desktop48-audio-$($run.Id)"
    $known=[System.Collections.Generic.HashSet[uint32]]::new()
    $records=while(!$run.HasExited -and $watch.Elapsed.TotalSeconds -lt 90) {
        $selected=@(Get-VoiceProcesses $run.Id $known)
        $browserCount=@($selected | Where-Object Name -eq 'msedgewebview2.exe').Count
        $privateBytes=($selected | Measure-Object -Property PrivatePageCount -Sum).Sum
        $run.Refresh()
        if ($run.HasExited) {break}
        [pscustomobject]@{
            Ms=$watch.ElapsedMilliseconds
            MainPrivateMiB=[Math]::Round($run.PrivateMemorySize64 / 1MB,2)
            VoiceProcesses=$selected.Count
            NativeVoiceProcesses=$selected.Count-$browserCount
            WebView2Processes=$browserCount
            VoicePrivateMiB=[Math]::Round($privateBytes / 1MB,2)
        }
        Start-Sleep -Milliseconds 340
    }
    if (!$run.WaitForExit(1500)) { throw 'Isolated audio check timed out.' }
    if (!$records) { throw 'Audio check produced no process samples.' }
    $remaining=@(Get-VoiceProcesses $run.Id $known)
    $records = @($records) + [pscustomobject]@{
        Ms=$watch.ElapsedMilliseconds
        MainPrivateMiB=0
        VoiceProcesses=$remaining.Count
        NativeVoiceProcesses=@($remaining | Where-Object Name -eq 'Desktop48.Voice.exe').Count
        WebView2Processes=@($remaining | Where-Object Name -eq 'msedgewebview2.exe').Count
        VoicePrivateMiB=[Math]::Round(($remaining | Measure-Object -Property PrivatePageCount -Sum).Sum / 1MB,2)
    }
    $records | Export-Csv (Join-Path $folder 'voice-memory.csv') -Encoding utf8
    $log=Get-Content -LiteralPath (Join-Path $folder 'audio.txt')
    Write-Output $folder
    $log | Where-Object {$_ -match 'First native playback|First 80 ms|Idle voice|final exit|FAIL|Exception'}
    $peak=($records | Measure-Object -Property VoicePrivateMiB -Maximum).Maximum
    $browserPeak=($records | Measure-Object -Property WebView2Processes -Maximum).Maximum
    Write-Output "Audio exit $($run.ExitCode), passes $(($log|Where-Object {$_ -like 'PASS*'}).Count), sample peak $peak MiB, peak WebView2 descendants $browserPeak, remaining $($remaining.Count)"
    if ($run.ExitCode -ne 0 -or $peak -le 0 -or $remaining.Count -ne 0 -or $browserPeak -ne 0) {
        throw 'Native audio check or process lifetime assertion failed.'
    }
} finally {
    if ($run) { $run.Dispose() }
    $env:TEMP=$previousTemp
    $env:TMP=$previousTmp
    Pop-Location
}
