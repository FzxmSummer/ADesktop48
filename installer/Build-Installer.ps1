#requires -Version 7.0
[CmdletBinding()]
param(
    [switch]$Offline,
    [switch]$Publish,
    [switch]$Validate
)
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Run on Windows x64.' }
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root '.build\installer38'
$app = Join-Path $root 'release\Avalonia-AOT-preview.38'
. "$PSScriptRoot\FfmpegPayload.ps1"
$setName = 'ADesktop48-1.0.0-preview.38-Setup-x64.exe'
$nuget = 'https://api.nuget.org/v3-flatcontainer/tools.innosetup/6.7.3/tools.innosetup.6.7.3.nupkg'
$digest = 'F780898E402FF80612CC8D9FCB8C6E02932BD1CB4C900FFDAA31F9341CFB49F4'
$tools = Join-Path $cache 'tools'
$pkg = Join-Path $tools 'tools.innosetup.6.7.3.nupkg'
$out = Join-Path $root 'output'
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
Push-Location -LiteralPath $root
try {
    foreach ($dir in @((Join-Path $root '.build'),$cache,$tools,$out)) {
        $item = New-Item -ItemType Directory -Path $dir -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Use a local build directory: $dir" }
    }
    $env:TEMP = (New-Item -ItemType Directory -Force -Path (Join-Path $cache 'temp')).FullName
    $env:TMP = $env:TEMP
    if ($Publish -or !(Test-Path -LiteralPath "$app\ADesktop48.exe")) {
        & "$root\aot\Publish-Avalonia.ps1" -Destination $app
    }
    $version = (Get-Item -LiteralPath "$app\ADesktop48.exe").VersionInfo.ProductVersion
    if ($version -notmatch '^1\.0\.0-preview\.38(\+.*)?$') { throw "Unexpected version: $version" }
    foreach ($file in @('Desktop48.Voice.exe','Desktop48.Sigua.exe','LICENSE.txt','licenses\dotnet.txt','libvlc\win-x64\libvlc.dll')) {
        if (!(Test-Path -LiteralPath (Join-Path $app $file) -PathType Leaf)) { throw "Missing $file" }
    }
    Assert-BundlePayload -Directory $app
    # Reuse only the pinned compiler archive, never the previous release's payload.
    if (!(Test-Path -LiteralPath $pkg)) {
        foreach ($previousCache in '.build\installer32\tools', '.build\installer17\tools', '.build\installer16\tools', '.build\installer15\tools') {
            $previous = Join-Path $root $previousCache (Split-Path -Leaf $pkg)
            if ((Test-Path -LiteralPath $previous -PathType Leaf) -and
                (Get-FileHash -LiteralPath $previous).Hash -eq $digest) {
                Copy-Item -LiteralPath $previous -Destination $pkg
                break
            }
        }
    }
    if (!(Test-Path -LiteralPath $pkg)) {
        if ($Offline) { throw "Missing Inno Setup tools: $pkg" }
        Invoke-WebRequest -Uri $nuget -OutFile $pkg -MaximumRetryCount 2
    }
    if ((Get-FileHash -LiteralPath $pkg).Hash -ne $digest) { throw 'Invalid Inno Setup tool archive.' }
    $local = Join-Path $tools 'inno'
    Expand-Archive -LiteralPath $pkg -DestinationPath $local -Force
    $compiler = Join-Path $local 'tools\ISCC.exe'
    foreach ($binary in @($compiler,"$local\tools\ISCmplr.dll","$local\tools\ISPP.dll")) {
        $signature = Get-AuthenticodeSignature -LiteralPath $binary
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notlike 'CN=Pyrsys B.V.,*') {
            throw "Unexpected Inno Setup signature: $binary"
        }
    }
    & $compiler /Q "$PSScriptRoot\Desktop48.iss"
    if ($LASTEXITCODE) { throw "Installer compilation failed: $LASTEXITCODE" }
    $bundle = Join-Path $cache "built\$setName"
    if ((Get-Item -LiteralPath $bundle).VersionInfo.ProductVersion.Trim() -ne '1.0.0-preview.38') {
        throw 'Installer version does not match the application.'
    }
    if ($Validate) { & "$PSScriptRoot\Test-Installer.ps1" -Setup $bundle }
    $hash = (Get-FileHash -LiteralPath $bundle).Hash
    $target = Join-Path $out $setName
    Copy-Item -LiteralPath $bundle -Destination $target -Force
    if ((Get-FileHash -LiteralPath $target).Hash -ne $hash) { throw 'Output copy failed validation.' }
    Set-Content -LiteralPath "$target.sha256" -Encoding ascii -Value "$hash  $setName"
    Write-Host "Built $target"
    Write-Host "SHA256 $hash"
}
finally {
    $env:TEMP = $oldTemp
    $env:TMP = $oldTmp
    Pop-Location
}
