# Build-time only. The application and installer never fetch or unpack archives.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$build = 'ffmpeg-9.1-essentials_build'
$archive = Join-Path $PSScriptRoot "$build.7z"
$expected = '835B9A733445BA7A56A37A26CF7BDE84E2F3CE7DA2A8EC984276BB2ABB1B922C'
if (!(Test-Path -LiteralPath $archive -PathType Leaf)) {
    $url = "https://github.com/GyanD/codexffmpeg/releases/download/9.1/$build.7z"
    $temp = "$archive.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        Invoke-WebRequest -Uri $url -OutFile $temp -MaximumRetryCount 2
        if ((Get-FileHash -LiteralPath $temp).Hash -ne $expected) { throw 'Invalid FFmpeg download.' }
        Move-Item -LiteralPath $temp -Destination $archive -Force
    } finally {
        if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
    }
}
if ((Get-FileHash -LiteralPath $archive).Hash -ne $expected) {
    throw 'The vendored FFmpeg 9.1 Essentials archive failed verification.'
}
$files = [ordered]@{
    'LICENSE' = @('LICENSE.txt','8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903')
    'README.txt' = @('README.txt','693A04EB542211FCEB84169B073578311C0FED751D716FF90806E0818C71E780')
    'bin/ffprobe.exe' = @('ffprobe.exe','DF0199F606FAA88E9AD192732A7C3987ACFB647663534C297772E17730611A08')
    'bin/ffmpeg.exe' = @('ffmpeg.exe','ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07')
}
$dest = (New-Item -ItemType Directory -Force -Path $Destination).FullName
$entries = @($files.Keys | ForEach-Object { "$build/$_" })
& "$env:SystemRoot\System32\tar.exe" -xf $archive -C $dest @entries
if ($LASTEXITCODE) { throw 'Could not extract FFmpeg. A tar.exe with 7z support is required to build.' }
foreach ($entry in $files.Keys) {
    $src = Join-Path $dest "$build/$entry"
    $name,$hash = $files[$entry]
    if ((Get-FileHash -LiteralPath $src).Hash -ne $hash) { throw "Invalid FFmpeg component $name" }
    Move-Item -LiteralPath $src -Destination (Join-Path $dest $name) -Force
}
