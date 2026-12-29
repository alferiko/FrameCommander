#requires -Version 7.0
[CmdletBinding()]
param([switch]$Versioned, [switch]$Portable, [switch]$Zip, [string]$OutputDirectory, [string]$Repository, [string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
if ($Repository -and $Repository -notmatch '\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/(?!\.{1,2}\z)[A-Za-z0-9_.-]{1,100}\z') {
    throw 'Expected a GitHub repository in the form owner/repo'
}
$root = $PSScriptRoot
$project = Join-Path $PSScriptRoot 'FrameControlCenter.csproj'
$name = 'FrameCommander'
$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw 'Expected a three-part release version' }
if ($Versioned) {
    $name += "-$version"
}
if ($Portable) { $name += '-Portable' }
$target = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path) } else { Join-Path $root "out\$name" }
# Publish to an empty staging directory. Never package a user's Settings, Cache or captures.
$stagingRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'obj\publish'))
$stage = Join-Path $stagingRoot ([guid]::NewGuid().ToString('N'))
$resources = Join-Path $stage 'resources'
$notices = Join-Path $resources 'licenses'
try {
    $buildOptions = @(
        '-p:CommanderResourceLayout=true',
        '-p:PublishSingleFile=false', '-p:PublishDocumentationFiles=false',
        '-p:SatelliteResourceLanguages=en%3Bru', '-p:UseSharedModel=true'
    )
    if ($Repository) { $buildOptions += "-p:CommanderRepository=$Repository" }
    # The helper and Commander use one set of runtime files, including in portable builds.
    $helper = Join-Path $root 'CompanionPC/CompanionPC.csproj'
    dotnet publish $helper -c Release -r win-x64 --self-contained $Portable.IsPresent.ToString().ToLowerInvariant() -o $resources "-p:Version=$version" @buildOptions
    if ($LASTEXITCODE -ne 0) { throw 'CompanionPC publish failed' }
    dotnet publish $project -c Release -r win-x64 --self-contained $Portable.IsPresent.ToString().ToLowerInvariant() -o $resources @buildOptions
    if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }
    foreach ($part in 'CompanionPC.exe','CompanionPC.dll','CompanionPC.deps.json','CompanionPC.runtimeconfig.json') {
        if (!(Test-Path -LiteralPath (Join-Path $resources $part) -PathType Leaf)) { throw "Missing $part" }
    }
    $native = @{
        'CompanionSensors.dll' = '0892CA02CAFF953F2685498FFBBC2DB076555BF95EDA05E91F7B1C018E006E05'
        'openvr_api.dll' = 'BAB8AC6EF64E68A9CA53315B0014D131088584B2EFDFA6DB511D67EC03CFCB4A'
    }
    foreach ($part in $native.Keys) {
        if ((Get-FileHash -LiteralPath (Join-Path $resources $part) -Algorithm SHA256).Hash -ne $native[$part]) {
            throw "Unexpected CompanionPC native dependency: $part"
        }
    }
    Move-Item -LiteralPath (Join-Path $resources 'Frame Commander.exe') -Destination $stage
    New-Item -ItemType Directory -Force $notices | Out-Null
    $assets = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'obj\project.assets.json') -Raw | ConvertFrom-Json
    $packages = $assets.packageFolders.PSObject.Properties.Name | Select-Object -First 1
    $licenses = @()
    foreach ($lib in $assets.libraries.PSObject.Properties) {
        if ($lib.Name -like 'Microsoft.NET.ILLink.*') { continue }
        $licenses += $lib.Value.path
    }
    $licenses += $assets.project.frameworks.PSObject.Properties.Value.downloadDependencies |
        Where-Object { $_.name -like '*.Runtime.win-x64' } |
        ForEach-Object { $_.name + '/' + $_.version.Split(',')[0].TrimStart('[') }
    foreach ($lib in $licenses) {
        $dir = Join-Path $packages $lib
        $prefix = ($lib -replace '/', '-')
        Get-ChildItem -LiteralPath $dir -File |
            Where-Object Name -Match '^(license|notice|third-party-notices)(\..*)?$' |
            ForEach-Object {
                $leaf = "$prefix-$($_.Name)"
                Copy-Item -LiteralPath $_.FullName -Destination (Join-Path $notices $leaf)
            }
    }
    Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'vendor') -File |
        Where-Object { $_.Name -like '*-LICENSE.txt' -or $_.Name -eq 'FramePort-Catalog.zip' } |
        ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $notices
        }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.md'),(Join-Path $PSScriptRoot 'SSH.md') -Destination $resources
    foreach ($doc in 'LICENSE','LICENSE.md','THIRD_PARTY_NOTICES.md','NOTICE.md','linux/README.md','setup/README.md','BUILD.md','SECURITY.md','CHANGELOG.md') {
        $source = Join-Path $root $doc
        if (Test-Path -LiteralPath $source -PathType Leaf) {
            $dest = Join-Path $resources $doc
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $dest) | Out-Null
            Copy-Item -LiteralPath $source -Destination $dest
        }
    }
    # A browser opening a local manual cannot fetch a binary file. Keep a single
    # offline copy of the model, also used as data by the desktop application.
    $model = Join-Path $PSScriptRoot 'ui/companion_cube.glb'
    if (Test-Path -LiteralPath $model -PathType Leaf) {
        $cube = [Convert]::ToBase64String([IO.File]::ReadAllBytes($model))
        [IO.File]::WriteAllText((Join-Path $resources 'ui/cube-data.js'),"const cubeBase64='$cube';",[Text.UTF8Encoding]::new($false))
    }
    if (Get-Command ConvertFrom-Markdown -ErrorAction SilentlyContinue) {
        & (Join-Path $PSScriptRoot 'readme.ps1') -Target $resources
    } else {
        Write-Warning 'PowerShell 7 is needed to include the interactive README.html.'
    }
    $included = @(Get-ChildItem -LiteralPath $stage -Recurse -File | ForEach-Object {
        $_.FullName.Substring($stage.Length+1).Replace('\','/')
    })
    New-Item -ItemType Directory -Force -Path $target | Out-Null
    Get-ChildItem -LiteralPath $stage | Copy-Item -Destination $target -Recurse -Force
    Get-Item -LiteralPath (Join-Path $target 'Frame Commander.exe') | Select-Object FullName,Length
    if (-not $Zip) { return }

    # Only distribute the files produced by this build, even in a used release directory.
    $out = if ($PackageDirectory) { [IO.Path]::GetFullPath($PackageDirectory, $PWD.Path) } else { Join-Path $root 'out' }
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    $archive = Join-Path $out "$name-win-x64.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $tempZip = "$archive.$([guid]::NewGuid().ToString('N')).part"
    try {
        $zipFile = [IO.Compression.ZipFile]::Open($tempZip,[IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($name in ($included | Sort-Object)) {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zipFile,(Join-Path $stage $name),$name)
            }
        } finally { $zipFile.Dispose() }
        Move-Item -LiteralPath $tempZip -Destination $archive -Force
    } finally {
        if (Test-Path -LiteralPath $tempZip) { Remove-Item -LiteralPath $tempZip }
    }
    Get-Item -LiteralPath $archive | Select-Object FullName,Length
} finally {
    if (Test-Path -LiteralPath $stage) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ((Split-Path -Parent $resolved) -eq $stagingRoot -and (Split-Path -Leaf $resolved) -match '^[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
