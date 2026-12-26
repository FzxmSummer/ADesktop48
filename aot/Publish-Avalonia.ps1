[CmdletBinding()]
param([string]$Destination = 'release\Avalonia-AOT-preview.32')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$previousTemp=$env:TEMP
$previousTmp=$env:TMP
$previousLib=$env:LIB
Push-Location $root
try {
    $env:TEMP=(New-Item -ItemType Directory -Force -Path '.build\temp').FullName
    $env:TMP=$env:TEMP
    $env:LIB=$null
    $stageName="avalonia-publish-$([guid]::NewGuid().ToString('N'))"
    $buildRoot=Get-Item -LiteralPath (Join-Path $root '.build') -Force
    if ($buildRoot.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Use a local .build directory.' }
    $stage=(New-Item -ItemType Directory -Path (Join-Path $buildRoot.FullName $stageName)).FullName
    dotnet publish aot\Desktop48.Avalonia -c Release -r win-x64 -p:DebugType=None -p:DebugSymbols=false -o $stage
    if ($LASTEXITCODE) { throw 'Native AOT publish failed.' }
    $program=Join-Path $stage 'ADesktop48.exe'
    $env:TEMP=(New-Item -ItemType Directory -Path (Join-Path $stage 'checks')).FullName
    $env:TMP=$env:TEMP
    $run=Start-Process -FilePath $program -ArgumentList '--check-ui' -WindowStyle Hidden -PassThru
    $tests=Join-Path $env:TEMP "Desktop48-ui-$($run.Id)\checks.txt"
    if (!$run.WaitForExit(60000) -or $run.ExitCode -ne 0) { throw "UI verification failed. See $tests" }
    Get-Content -LiteralPath $tests | Select-Object -Last 1
    $testLog=Join-Path $buildRoot.FullName 'latest-publish-checks.txt'
    Copy-Item -LiteralPath $tests -Destination $testLog -Force
    Write-Output "Tests $testLog"
    $out=(New-Item -ItemType Directory -Force -Path $Destination).FullName
    $active = Get-Process -Name ADesktop48,Desktop48.Sigua,Desktop48.Voice -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and (Split-Path -Parent $_.Path) -eq $out }
    if ($active) { throw "Please close the running copy. Verified build available in $stage" }
    foreach ($file in Get-ChildItem -LiteralPath $stage -File | Where-Object Extension -ne '.pdb') {
        Copy-Item -LiteralPath $file.FullName -Destination $out -Force
    }
    foreach ($folder in 'libvlc','licenses','ffmpeg') {
        Copy-Item -LiteralPath (Join-Path $stage $folder) -Destination $out -Recurse -Force
    }
    Write-Output "Published $out"
    # A failed publish retains its diagnostics. On success, reclaim only this run's scratch directory.
    $env:TEMP=$previousTemp
    $env:TMP=$previousTmp
    $scratch=Get-Item -LiteralPath $stage -Force
    $expected=Join-Path (Join-Path $root '.build') $stageName
    if ((Resolve-Path -LiteralPath $stage).Path -eq $expected -and $scratch.FullName -eq $expected -and
        $scratch.Parent.FullName -eq $buildRoot.FullName -and
        !(($scratch.Attributes -bor $scratch.Parent.Attributes) -band [IO.FileAttributes]::ReparsePoint) -and
        !$out.StartsWith($stage, [StringComparison]::OrdinalIgnoreCase)) {
        Remove-Item -LiteralPath $scratch.FullName -Recurse -Force
    }
}
finally {
    $env:TEMP=$previousTemp
    $env:TMP=$previousTmp
    $env:LIB=$previousLib
    Pop-Location
}
