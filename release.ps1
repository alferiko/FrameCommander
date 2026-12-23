#requires -Version 7.0
# Local packaging only. The tagged GitHub Actions workflow handles publication.
[CmdletBinding()]
param(
    [string]$Repository = 'alferiko/FrameCommander',
    [string]$Tag,
    [string]$Compiler,
    [switch]$AllowDirty,
    [switch]$SourceArchive
)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or -not [Environment]::Is64BitProcess) { throw 'Use 64-bit PowerShell 7 on Windows x64' }
if ($Repository -cnotmatch '\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/(?!\.{1,2}\z)[A-Za-z0-9_.-]{1,100}\z') {
    throw 'Expected a GitHub repository in the form owner/repo'
}
if ($Compiler) { $Compiler = (Resolve-Path -LiteralPath $Compiler).Path }

# The public source archive contains both projects but no Git metadata.
$hasGit = Test-Path -LiteralPath (Join-Path $PSScriptRoot '.git')
if ($SourceArchive -and ($hasGit -or $AllowDirty)) { throw 'Use -SourceArchive only in an extracted source archive without .git.' }
if (!$SourceArchive -and !$hasGit) { throw 'Missing .git. For an extracted source archive, specify -SourceArchive.' }

function Assert-CleanSource {
    if ($SourceArchive) { return }
    # Ignored files in these folders would still be embedded by the SDK.
    $ignored = git ls-files --others --ignored --exclude-standard -- ':(top,glob)ui/*' ':(top,glob)vendor/*' ':(top,glob)remote/*.py' ':(top,glob)Languages/*.json'
    if ($LASTEXITCODE -ne 0 -or $ignored) { throw 'Cannot verify embedded resources or ignored files are present in resource paths.' }
    if ($AllowDirty) { return }
    $status = git status --porcelain=v1 --untracked-files=all
    if ($LASTEXITCODE -ne 0) { throw 'Cannot check Git status' }
    if ($status) { throw 'Commit or set aside local changes first. Use -AllowDirty for a local build.' }
    $head = git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or ($revision -and $head -ne $revision)) { throw 'Missing or changed Git revision' }
    return $head
}

# Refuse to overwrite unknown files or follow links in the destination folder.
function Get-ReleaseFolder([string]$Parent, [string]$Name) {
    $path = Join-Path $Parent $Name
    if (!(Test-Path -LiteralPath $path)) { New-Item -ItemType Directory -Path $path | Out-Null }
    $item = Get-Item -LiteralPath $path -Force
    if (!$item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a normal directory: $path"
    }
    return $item.FullName
}

function Get-PackageChecksums([string]$Folder, [string[]]$Names) {
    foreach ($name in $Names) {
        $file = Get-Item -LiteralPath (Join-Path $Folder $name) -Force
        if ($file.PSIsContainer -or !$file.Length -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Invalid package: $name"
        }
        $digest = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$digest  $name"
    }
}

$stage = $null
Push-Location -LiteralPath $PSScriptRoot
try {
    $version = ([xml](Get-Content -LiteralPath 'FrameControlCenter.csproj' -Raw)).Project.PropertyGroup.Version
    $linuxVersion = ([xml](Get-Content -LiteralPath 'linux/FrameCommander.Linux.csproj' -Raw)).Project.PropertyGroup.Version
    if (!$Tag) { $Tag = "v$version" }
    if ($version -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z' -or $version -ne $linuxVersion -or $Tag -cne "v$version") {
        throw "Tag $Tag must match both project versions ($version, $linuxVersion)"
    }
    if ($AllowDirty) { Write-Warning 'Local build. Git cleanliness check disabled.' }
    $revision = $null
    $revision = Assert-CleanSource

    $work = Get-ReleaseFolder (Get-ReleaseFolder $PSScriptRoot 'build') 'release'
    $stage = Get-ReleaseFolder $work ([guid]::NewGuid().ToString('N'))
    $assets = Get-ReleaseFolder $stage 'assets'
    $prefix = "FrameCommander-$version"
    $linux = "$prefix-linux-x64-preview.tar.gz"
    $names = @("$prefix-win-x64.zip", "$prefix-Portable-win-x64.zip", "$prefix-Setup-x64.exe", $linux)
    $windows = @{ Repository = $Repository; PackageDirectory = $assets }
    & ./build.ps1 @windows -Versioned -Zip -OutputDirectory (Join-Path $stage 'win')
    & ./build.ps1 @windows -Versioned -Zip -Portable -OutputDirectory (Join-Path $stage 'portable')
    & ./build-setup.ps1 @windows -Compiler $Compiler
    $linuxOut = Join-Path $stage 'linux'
    python -B linux/build.py --repository $Repository --out $linuxOut
    if ($LASTEXITCODE) { throw 'Linux build failed' }
    Copy-Item -LiteralPath (Join-Path $linuxOut $linux) -Destination $assets
    $null = Assert-CleanSource

    $packages = @(Get-ChildItem -LiteralPath $assets -Force)
    if ($packages.Count -ne $names.Count -or ($packages | Where-Object { $_.PSIsContainer -or $_.Name -cnotin $names })) {
        throw 'Unexpected release package list'
    }
    $sums = Get-PackageChecksums $assets $names
    [IO.File]::WriteAllText((Join-Path $assets 'SHA256SUMS.txt'), ($sums -join [char]10) + [char]10, [Text.Encoding]::ASCII)
    $files = $names + 'SHA256SUMS.txt'
    $out = Get-ReleaseFolder (Get-ReleaseFolder $PSScriptRoot 'out') 'release'
    $destination = Get-ReleaseFolder $out $Tag
    foreach ($entry in Get-ChildItem -LiteralPath $destination -Force) {
        if ($entry.PSIsContainer -or $entry.Name -cnotin $files -or $entry.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
            throw "Unexpected entry in $destination. Move it before building again."
        }
    }
    # Publish the manifest last. Never take packages from previous runs.
    foreach ($name in $files) {
        [IO.File]::Move((Join-Path $assets $name), (Join-Path $destination $name), $true)
    }
    $checksums = Get-PackageChecksums $destination $names
    if ((Get-Content -LiteralPath (Join-Path $destination 'SHA256SUMS.txt') -Raw) -cne (($checksums -join [char]10) + [char]10)) {
        throw 'Final package checksums differ from the manifest'
    }
    Write-Host "Release prepared at $destination"
    $sums
} finally {
    if ($stage -and (Test-Path -LiteralPath $stage)) {
        $dir = Get-Item -LiteralPath $stage -Force
        if ($dir.Parent.FullName -eq $work) {
            if ($dir.Name -match '\A[a-f0-9]{32}\z' -and !$dir.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
                Remove-Item -LiteralPath $dir.FullName -Recurse -Force
            }
        }
    }
    Pop-Location
}
