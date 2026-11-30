$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cache = Join-Path $root 'dist\local-ai-cache'
$destination = Join-Path $root 'dist\ai-runtime'
[void](New-Item -ItemType Directory -Path $cache, $destination -Force)

$archivePath = Join-Path $cache 'stable-diffusion-cpu.zip'
$archiveHash = 'd0e72f55010c233624710cce14687c1ef1a4ed22fe35b4d0b086b2b015b34a78'
if (-not (Test-Path -LiteralPath $archivePath) -or (Get-FileHash -LiteralPath $archivePath).Hash -ne $archiveHash) {
    $uri = 'https://github.com/leejet/stable-diffusion.cpp/releases/download/master-1154-3d0df00/sd-master-3d0df00-bin-win-cpu-x64.zip'
    $pending = "$archivePath.$([guid]::NewGuid()).download"
    try {
        curl.exe --fail --location --silent --show-error --retry 2 --max-time 180 --output $pending $uri
        if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath $pending).Hash -ne $archiveHash) {
            throw 'Could not download and verify the AI runtime.'
        }
        Move-Item -LiteralPath $pending -Destination $archivePath -Force
    }
    finally {
        if (Test-Path -LiteralPath $pending) { Remove-Item -LiteralPath $pending }
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::OpenRead($archivePath)
try {
    foreach ($entry in $archive.Entries) {
        if ($entry.Name -eq 'sd-cli.exe' -or $entry.Name -match '\.(dll|txt)$') {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $destination $entry.Name), $true)
        }
    }
}
finally {
    $archive.Dispose()
}
