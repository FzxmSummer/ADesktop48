#requires -Version 7.0
# Install and uninstall only inside a fresh directory. /ISOLATED suppresses
# real shortcuts, normal app launch and the uninstall registry entry.
[CmdletBinding()]
param(
    [string]$Setup
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\FfmpegPayload.ps1"
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root '.build\installer38'
$release = Join-Path $root 'release\Avalonia-AOT-preview.38'
if (!$Setup) { $Setup = Join-Path $root 'output\ADesktop48-1.0.0-preview.38-Setup-x64.exe' }
$Setup = (Resolve-Path -LiteralPath $Setup).Path
$work = (New-Item -ItemType Directory -Path (Join-Path $cache ('check-' + [guid]::NewGuid().ToString('N').Substring(0,8)))).FullName
$dest = Join-Path $work '验证 安装\Desktop48'
$summary = Join-Path $work 'test-results.txt'
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
$oldBrowser = $env:WEBVIEW2_BROWSER_EXECUTABLE_FOLDER
$didRepair = $false

function Write-BundleResult([string]$Text) {
    Add-Content -LiteralPath $summary -Encoding utf8 -Value $Text
    Write-Output $Text
}
function Invoke-BundleCheck([string]$File, [string]$Options) {
    $proc = Start-Process -FilePath $File -ArgumentList $Options -WindowStyle Hidden -PassThru
    if (!$proc.WaitForExit(150000)) { throw "Timeout during $Options" }
    if ($proc.ExitCode -ne 0) { throw "Exit code $($proc.ExitCode) during $Options. Logs at $work" }
}
function Test-PayloadFile([string]$Original, [string]$Installed) {
    if ((Get-FileHash -LiteralPath $Original).Hash -ne (Get-FileHash -LiteralPath $Installed).Hash) {
        throw "Installed file mismatch at $Installed"
    }
}

function Invoke-InstallPhase([string]$Phase) {
    $log = Join-Path $work "$Phase.log"
    $options = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /ISOLATED=1 /DIR="' + $dest + '" /LOG="' + $log + '"'
    Invoke-BundleCheck $Setup $options
    if (!(Select-String -LiteralPath $log -SimpleMatch 'Installation process succeeded.') -or
        (Select-String -LiteralPath $log -Pattern 'RuntimeCheck\.exe|MicrosoftEdgeWebView2.*\.exe|--check-runtime|--authorize')) {
        throw "Expected a completed installation without any WebView2 checks, see $log"
    }
    Write-BundleResult "PASS $Phase in a path with Chinese characters and spaces, no WebView2 setup or detection"
}

try {
    $env:TEMP = $work
    $env:TMP = $work
    # Only children of this test inherit an invalid fixed-version browser path.
    $env:WEBVIEW2_BROWSER_EXECUTABLE_FOLDER = Join-Path $work 'missing-browser'
    Write-Host "Results at $work"
    Write-BundleResult "Installer SHA256 $((Get-FileHash -LiteralPath $Setup).Hash)"
    Invoke-InstallPhase 'install'
    $files = Get-ChildItem -LiteralPath $dest -File -Force -Recurse
    Assert-BundlePayload -Directory $dest
    Write-BundleResult 'PASS installed FFmpeg 9.1 with exactly four pinned files and no WebView2 runtime'
    $total = ($files | Measure-Object -Property Length -Sum).Sum
    Write-BundleResult "PASS fresh install with uninstaller and shortcuts $total bytes"
    & python -B "$PSScriptRoot\check_pe.py" $dest --out "$work\pe.txt" | Out-Null
    if ($LASTEXITCODE) { throw "Check $work\pe.txt for PE import issues" }
    Write-BundleResult ('PASS ' + (Get-Content -LiteralPath "$work\pe.txt")[1])

    foreach ($name in 'ui','audio','ffmpeg') {
        Invoke-BundleCheck "$dest\ADesktop48.exe" "--check-$name"
        $leaf = if ($name -eq 'ui') { 'checks.txt' } else { "$name.txt" }
        $result = Get-Content -Path "$work\Desktop48-$name-*\$leaf"
        if (!($result -match '^PASS ') -or ($result -match '^FAIL ')) { throw "Check $name failed" }
        Write-BundleResult "PASS $name $(@($result -match '^PASS ').Count) checks with a missing browser path"
    }
    # Simulate a user file and an already present tool. The inert marker is
    # inserted only after app tests have finished and is never executed.
    Set-Content -LiteralPath "$dest\user-kept.txt" -Value 'preserve'
    $null = New-Item -ItemType Directory -Path "$dest\ffmpeg" -Force
    Set-Content -LiteralPath "$dest\ffmpeg\ffmpeg.exe" -Value 'keep-existing-tool'
    Set-Content -LiteralPath "$dest\安装说明.txt" -Value 'repair'
    Set-Content -LiteralPath "$dest\ffmpeg\9.1\README.txt" -Value 'repair'
    Invoke-InstallPhase 'repair'
    Assert-BundlePayload -Directory $dest -AllowExistingTool
    Write-BundleResult 'PASS repair restored the bundled FFmpeg 9.1 files'
    if ((Get-Content -LiteralPath "$dest\ffmpeg\ffmpeg.exe") -ne 'keep-existing-tool') {
        throw 'Repair replaced an existing tool'
    }
    $didRepair = $true
    Write-BundleResult 'PASS repair retained an existing ffmpeg\ffmpeg.exe marker'
    $count = 0
    foreach ($f in Get-ChildItem -LiteralPath $release -File -Recurse) {
        $relative = [IO.Path]::GetRelativePath($release,$f.FullName)
        Test-PayloadFile $f.FullName (Join-Path $dest $relative)
        ++$count
    }
    Test-PayloadFile "$PSScriptRoot\安装说明.txt" "$dest\安装说明.txt"
    Write-BundleResult "PASS SHA256 for $($count + 1) installed files including the repaired text file"
    $shell = New-Object -ComObject WScript.Shell
    foreach ($kind in 'desktop','programs') {
        $shortcut = $shell.CreateShortcut("$dest\test-links\$kind\ADesktop48.lnk")
        if ($shortcut.TargetPath -ne "$dest\ADesktop48.exe" -or $shortcut.WorkingDirectory -ne $dest) {
            throw "Incorrect $kind shortcut"
        }
    }
    Write-BundleResult 'PASS desktop and Start Menu shortcuts, redirected to the test directory'
}
finally {
    try {
        $uninstaller = "$dest\uninstall\unins000.exe"
        if ((Test-Path -LiteralPath $uninstaller -PathType Leaf) -and
            (Resolve-Path -LiteralPath $uninstaller).Path -eq $uninstaller -and
            $dest.StartsWith($work + '\',[StringComparison]::OrdinalIgnoreCase)) {
            Invoke-BundleCheck $uninstaller ('/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG="' + $work + '\uninstall.log"')
            # The self-uninstaller returns to its caller before the worker
            # finishes removing its own binary and closing the log.
            $deadline = [Environment]::TickCount64 + 20000
            do {
                Start-Sleep -Milliseconds 150
                $complete = (Test-Path -LiteralPath "$work\uninstall.log") -and
                    (Select-String -LiteralPath "$work\uninstall.log" -SimpleMatch 'Uninstallation process succeeded.')
            } until ($complete -or [Environment]::TickCount64 -ge $deadline)
            if (!$complete) { throw 'Uninstall did not report success' }
            if ($didRepair -and ((Get-Content -LiteralPath "$dest\user-kept.txt") -ne 'preserve' -or
                (Get-Content -LiteralPath "$dest\ffmpeg\ffmpeg.exe") -ne 'keep-existing-tool')) { throw 'Non-package file damaged' }
            $left = @(Get-ChildItem -LiteralPath $dest -File -Recurse -Force -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -notin "$dest\user-kept.txt","$dest\ffmpeg\ffmpeg.exe" })
            if ($left.Count) { throw "After uninstall: $($left.Name -join ', ')" }
            if ($didRepair) { Write-BundleResult 'PASS uninstall removed all packaged files and kept the user file and external tool marker' }
        }
    }
    finally { $env:TEMP = $oldTemp; $env:TMP = $oldTmp; $env:WEBVIEW2_BROWSER_EXECUTABLE_FOLDER = $oldBrowser }
}
