#requires -Version 7.0
[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
Push-Location -LiteralPath $root
try {
    $version=([xml](Get-Content -LiteralPath 'aot/Desktop48.Avalonia/Desktop48.Avalonia.csproj' -Raw)).Project.PropertyGroup.Version
    if ($version -notmatch '^1\.0\.0-preview\.(\d+)$') { throw "Unsupported MSI version $version" }
    $serial=$Matches[1]
    $work=(New-Item -ItemType Directory -Path ".build\msi$serial" -Force).FullName
    $release=(Resolve-Path "release\Avalonia-AOT-preview.$serial").Path
    $actual=(Get-Item -LiteralPath "$release\ADesktop48.exe").VersionInfo.ProductVersion.Split('+')[0]
    if ($actual -ne $version) { throw "Expected $version, found $actual" }
    . "$PSScriptRoot\FfmpegPayload.ps1"
    Assert-BundlePayload -Directory $release
    $tools=Join-Path $work 'tools'
    $wix=Join-Path $tools 'wix.exe'
    if (!(Test-Path -LiteralPath $wix)) {
        dotnet tool install wix --version 5.0.2 --tool-path $tools --source https://api.nuget.org/v3/index.json
        if ($LASTEXITCODE) { throw 'Could not install WiX' }
    }
    $name="ADesktop48-$version-Setup-x64.msi"
    $msi=Join-Path $work $name
    python -B "$PSScriptRoot\msi_source.py" $version "$work\setup.wxs"
    if ($LASTEXITCODE) { throw 'WiX source generation failed' }
    & $wix build -arch x64 -pdbtype none -cc "$work\cabs" -intermediatefolder "$work\obj" -out $msi "$work\setup.wxs"
    if ($LASTEXITCODE) { throw 'WiX build failed' }

    # Use Windows Installer's administrative image mode to extract all embedded
    # cabinets. It leaves the installed product and existing shortcuts alone.
    $test=(New-Item -ItemType Directory -Path (Join-Path $work ('inspect-'+[guid]::NewGuid().ToString('N')))).FullName
    $path=Join-Path $test '离线 安装'
    $run=Start-Process -FilePath "$env:SystemRoot\System32\msiexec.exe" -ArgumentList ('/a "'+$msi+'" /qn /norestart TARGETDIR="'+$path+'" /L*v "'+$test+'\extract.log"') -WindowStyle Hidden -Wait -PassThru
    if ($run.ExitCode) { throw "Windows Installer extraction error $($run.ExitCode). See $test\extract.log" }
    $main=@(Get-ChildItem -LiteralPath $path -Recurse -File -Filter 'ADesktop48.exe')
    if ($main.Count -ne 1) { throw 'Missing or duplicate application files.' }
    $dest=$main[0].DirectoryName
    Assert-BundlePayload -Directory $dest
    $files=@(Get-ChildItem -LiteralPath $release -Recurse -File)
    foreach ($src in $files) {
        $relative=[IO.Path]::GetRelativePath($release,$src.FullName)
        if ((Get-FileHash -LiteralPath $src.FullName).Hash -ne (Get-FileHash -LiteralPath (Join-Path $dest $relative)).Hash) { throw "Payload differs: $relative" }
    }
    if ((Get-FileHash -LiteralPath "$work\安装说明.txt").Hash -ne (Get-FileHash -LiteralPath "$dest\安装说明.txt").Hash) { throw 'Incorrect MSI instructions' }
    Write-Output "Verified $($files.Count+1) files in $dest"
    $output=(New-Item -ItemType Directory -Path output -Force).FullName
    $target=Join-Path $output $name
    Copy-Item -LiteralPath $msi -Destination $target -Force
    $hash=(Get-FileHash -LiteralPath $target).Hash
    if ($hash -ne (Get-FileHash -LiteralPath $msi).Hash) { throw 'Output mismatch' }
    Set-Content -LiteralPath "$target.sha256" -Encoding ascii -Value "$hash  $name"
    Write-Output "Built $target  SHA256 $hash"
} finally { Pop-Location }
