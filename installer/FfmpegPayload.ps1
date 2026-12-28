#requires -Version 7.0
# Check the same pinned files before packaging, after installation and after repair.
function Assert-BundlePayload([string]$Directory, [switch]$AllowExistingTool) {
    $hashes = @{
        'ffmpeg.exe' = 'ED8F66CB877087A96F5BBB40A2944F0E764F2AD8870D5CB647360D912E62BC07'
        'ffprobe.exe' = 'DF0199F606FAA88E9AD192732A7C3987ACFB647663534C297772E17730611A08'
        'LICENSE.txt' = '8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903'
        'README.txt' = '693A04EB542211FCEB84169B073578311C0FED751D716FF90806E0818C71E780'
    }
    $base = (Get-Item -LiteralPath $Directory -Force).FullName
    $allowed = @($hashes.Keys | ForEach-Object { Join-Path $base "ffmpeg\9.1\$_" })
    if ($AllowExistingTool) { $allowed += Join-Path $base 'ffmpeg\ffmpeg.exe' }
    foreach ($item in Get-ChildItem -LiteralPath $base -Force -Recurse) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Extension -in '.pdb','.log','.tmp','.db') {
            throw "Unexpected file or link in application directory: $($item.FullName)"
        }
        if ($item.PSIsContainer -or $item.FullName -in $allowed) { continue }
        if ($item.FullName.StartsWith("$base\ffmpeg\",[StringComparison]::OrdinalIgnoreCase) -or
            $item.Name -match '^(ffmpeg|ffprobe|ffplay|msedgewebview2|MicrosoftEdgeWebView2.*|RuntimeCheck)\.exe$|^FFmpeg-.*-Source\.zip$') {
            throw "Unexpected tool, source archive or browser: $($item.FullName)"
        }
    }
    foreach ($file in $hashes.Keys) {
        $target = Join-Path $base "ffmpeg\9.1\$file"
        if (!(Test-Path -LiteralPath $target -PathType Leaf) -or
            (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $hashes[$file]) {
            throw "Missing FFmpeg file or SHA256 mismatch: $target"
        }
    }
}
