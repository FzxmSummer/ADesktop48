#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$VoiceExe='release\Avalonia-AOT-preview.32\Desktop48.Voice.exe',
    [switch]$Endpoint
)
$ErrorActionPreference='Stop'
function Get-VoiceWebViewCount([uint32]$RootId) {
    $descendants = [System.Collections.Generic.HashSet[uint32]]::new()
    $web = Get-CimInstance -Query "SELECT ProcessId,ParentProcessId FROM Win32_Process WHERE Name='msedgewebview2.exe'"
    do {
        $added = $false
        foreach ($p in $web) {
            if (($p.ParentProcessId -eq $RootId -or $descendants.Contains($p.ParentProcessId)) -and
                $descendants.Add($p.ProcessId)) { $added = $true }
        }
    } while ($added)
    return $descendants.Count
}
$previousTemp=$env:TEMP
$previousTmp=$env:TMP
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    $env:TEMP=(New-Item -ItemType Directory -Path ".build\voice-starts-$([guid]::NewGuid().ToString('N'))").FullName
    $env:TMP=$env:TEMP
    # Synthesized test data only. Head = samples in 0–80 ms, Tail = reference in 820–900 ms.
    $fixture=Join-Path $env:TEMP '首帧 marker.wav'
    $wr=[System.IO.BinaryWriter]::new([IO.File]::Create($fixture))
    try {
    $wr.Write([Text.Encoding]::ASCII.GetBytes('RIFF'))
    $wr.Write([int]96036)
    $wr.Write([Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
    $wr.Write([int]16);$wr.Write([int16]1);$wr.Write([int16]1)
    $wr.Write([int]48000); $wr.Write([int]96000); $wr.Write([int16]2);$wr.Write([int16]16)
    $wr.Write([Text.Encoding]::ASCII.GetBytes('data'));$wr.Write([int]96000)
    $rng=[Random]::new(48)
    for($i=0;$i -lt 48000;$i++){
     $value=if($i -lt 3840){3200}elseif($i -ge (43200-3840) -and $i -lt 43200){7500}else{0}
     if($rng.Next(2) -eq 0){$value=-$value}
     $wr.Write([int16]$value)
    }
    } finally { $wr.Dispose() }
    # Both modes are silent. The default uses a synthetic clock. -Endpoint
    # submits the inspected buffers with AUDCLNT_BUFFERFLAGS_SILENT.
    $mode=if($Endpoint){'--check-wasapi'}else{'--check-voice'}
    $pi=[Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $VoiceExe).Path,$mode)
    $pi.RedirectStandardInput=$true;$pi.RedirectStandardOutput=$true; $pi.StandardInputEncoding=[Text.UTF8Encoding]::new($false)
    $pi.UseShellExecute=$false; $pi.CreateNoWindow=$true; $pi.WindowStyle='Hidden'
    $trials=foreach($n in 1..12){
     $sw=[Diagnostics.Stopwatch]::StartNew()
     $pr=[Diagnostics.Process]::Start($pi)
     $line="";$samples="";$playingMs=$null;$webCount=$null
     try{
     $ready=$pr.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(23)).GetAwaiter().GetResult()
     if ($ready -ne 'ready') {throw "no player"}
     $readyMs=$sw.ElapsedMilliseconds
     $pr.StandardInput.WriteLine("play`t1`t2`t0`t$fixture")
     while($sw.ElapsedMilliseconds -lt 25000) {
        $line=$pr.StandardOutput.ReadLineAsync().WaitAsync([TimeSpan]::FromSeconds(6)).GetAwaiter().GetResult()
        if ($line -match '^playing\t' -and $null -eq $playingMs) {
            $playingMs=$sw.ElapsedMilliseconds
            $webCount=Get-VoiceWebViewCount $pr.Id
        }
        if ($line -match '^probe\t'){$samples=$line}
        if(!$line -or $line -match '^(ended|error|unsupported)\t'){break}
     }
     } finally {
        try {
            $pr.StandardInput.Close()
            if (!$pr.WaitForExit(3000)) { throw 'Voice helper did not exit after EOF.' }
            $code=$pr.ExitCode
        } finally { $pr.Dispose() }
     }
     $ok= $code -eq 0 -and $samples -eq "probe`t1`t2`t3840`t3840" -and
          $line -eq "ended`t1`t2`t0`t1000" -and $null -ne $playingMs -and $webCount -eq 0
     [pscustomobject]@{Trial=$n; Mode=$mode; ReadyMs=$readyMs; PlayingMs=$playingMs
        Head=$samples.Split("`t")[3]; Tail=$samples.Split("`t")[4]; WebView2Processes=$webCount; ExitCode=$code; Passed=$ok}
    }
    $trials|Format-Table
    $trials|Export-Csv -LiteralPath (Join-Path $env:TEMP 'native-starts.csv') -Encoding utf8
    if($trials|Where-Object {!$_.Passed}){throw 'Marker run failed'}
    Write-Output $env:TEMP
} finally {
    $env:TEMP=$previousTemp
    $env:TMP=$previousTmp
    Pop-Location
}
