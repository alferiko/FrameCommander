#requires -Version 7.0
[CmdletBinding()]
param([string]$Compiler, [string]$Repository, [string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
if ($Repository -and $Repository -notmatch '\A[A-Za-z0-9](?:[A-Za-z0-9-]{0,37}[A-Za-z0-9])?/(?!\.{1,2}\z)[A-Za-z0-9_.-]{1,100}\z') {
    throw 'Expected a GitHub repository in the form owner/repo'
}
$root = $PSScriptRoot
$work = (New-Item -ItemType Directory -Force -Path (Join-Path $root 'build/setup')).FullName
$project = [xml](Get-Content -LiteralPath (Join-Path $PSScriptRoot 'FrameControlCenter.csproj') -Raw)
$version = $project.Project.PropertyGroup.Version
if ($version -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw 'Expected a three-part release version' }

function Get-SetupCompiler {
    if ($Compiler) { return (Resolve-Path -LiteralPath $Compiler).Path }
    $dir = Join-Path $work 'inno'
    $iscc = Join-Path $dir 'ISCC.exe'
    if (!(Test-Path -LiteralPath $iscc)) {
        $package = 'innosetup-7.1.1-x64.exe'
        $file = Join-Path $work $package
        if (!(Test-Path -LiteralPath $file)) {
            Invoke-WebRequest -Uri "https://github.com/jrsoftware/issrc/releases/download/is-7_1_1/$package" -OutFile $file
        }
        if ((Get-FileHash -LiteralPath $file).Hash -ne '8a5a6711c3766a6e5fb74f280ba0e3551e719ce94538d901fdbd1f8f9920b3f0' -or
            (Get-AuthenticodeSignature -LiteralPath $file).Status -ne 'Valid') {
            throw 'Inno Setup package checksum or signature mismatch'
        }
        $proc = Start-Process -FilePath $file -ArgumentList @('/PORTABLE=1','/VERYSILENT','/SP-','/SUPPRESSMSGBOXES',
            '/NORESTART','/CURRENTUSER','/NOICONS',('/DIR="'+$dir+'"')) -WindowStyle Hidden -PassThru -Wait
        if ($proc.ExitCode -ne 0) { throw "Inno Setup extraction failed ($($proc.ExitCode))" }
    }
    if ((Get-FileHash -LiteralPath $iscc).Hash -ne 'e0f9f1dc32032650c6629f6dee41eb6d20ba140e4e3c07c25d8a24f9ba781644') {
        throw 'Unexpected ISCC binary. Supply a trusted Inno Setup 7 compiler with -Compiler.'
    }
    $iscc
}

# Use the original PNG entry from the app's multi-size icon.
function Export-SetupIcon([string]$Path) {
    $data = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'frame.ico'))
    for ($i=0; $i -lt [BitConverter]::ToUInt16($data,4); $i++) {
        $entry = 6+16*$i
        $pos = [BitConverter]::ToInt32($data,$entry+12)
        $size = [BitConverter]::ToInt32($data,$entry+8)
        if ($data[$entry] -eq 128 -and $data[$pos] -eq 137) {
            [IO.File]::WriteAllBytes($Path,$data[$pos..($pos+$size-1)])
            return
        }
    }
    throw 'Missing 128px PNG in frame.ico'
}

# Windows provides the .NET Framework compiler independently of the app's .NET 8 runtimes.
function New-SetupPackage([string]$Stage, [string]$Name, [string]$Version) {
    $compilerPath = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
    $source = Join-Path $PSScriptRoot 'setup/LanguagePicker.cs'
    $icon = Join-Path $PSScriptRoot 'frame.ico'
    Push-Location -LiteralPath $Stage
    try {
        "[assembly: System.Reflection.AssemblyVersion(""$Version.0"")]" |
            Set-Content -LiteralPath 'Version.cs' -Encoding utf8
        $options = @('/nologo','/target:winexe','/platform:x64','/optimize+','/codepage:65001',
            "/win32icon:$icon",'/resource:small.png,Header.png','/resource:Setup.exe,Setup.exe',"/out:$Name.exe")
        & $compilerPath @options $source 'Version.cs'
        if ($LASTEXITCODE) { throw "Setup language picker compilation failed ($LASTEXITCODE)" }
    } finally { Pop-Location }
}

$iscc = Get-SetupCompiler
$out = if ($PackageDirectory) { [IO.Path]::GetFullPath($PackageDirectory, $PWD.Path) }
    else { Join-Path $root 'out' }
New-Item -ItemType Directory -Force -Path $out | Out-Null
$stage = Join-Path $work ([guid]::NewGuid().ToString('N'))
$payload = Join-Path $stage 'app'
$baseName = "FrameCommander-$version-Setup-x64"
try {
    # Never point the installer at a release folder that may already contain user data.
    & (Join-Path $PSScriptRoot 'build.ps1') -OutputDirectory $payload -Repository $Repository
    $exe = Get-Item -LiteralPath (Join-Path $payload 'Frame Commander.exe')
    $config = Get-Content -LiteralPath (Join-Path $payload 'resources/Frame Commander.runtimeconfig.json') -Raw | ConvertFrom-Json
    $frameworks = $config.runtimeOptions.frameworks
    if ($exe.VersionInfo.ProductVersion -ne $version -or $exe.Length -gt 1MB -or
        $frameworks.Count -ne 3 -or ($frameworks | Where-Object { $_.version -notlike '8.0.*' }) -or
        ($frameworks.name -notcontains 'Microsoft.NETCore.App') -or
        ($frameworks.name -notcontains 'Microsoft.WindowsDesktop.App') -or
        ($frameworks.name -notcontains 'Microsoft.AspNetCore.App')) {
        throw 'Review the installer prerequisites for the new target runtimes'
    }
    $helper = Get-Item -LiteralPath (Join-Path $payload 'resources/CompanionPC.exe')
    if ($helper.VersionInfo.ProductVersion -ne $version -or $helper.Length -gt 1MB) { throw 'Unexpected CompanionPC host' }
    $bad = Get-ChildItem -LiteralPath $payload -Recurse -Force | Where-Object {
        $_.Name -in @('Settings','Cache','Backups','Pictures','Videos','devices.json','meta.protected','coreclr.dll',
            'System.Private.CoreLib.dll','hostfxr.dll','hostpolicy.dll','msedgewebview2.exe') -or
            ($_.Extension -eq '.exe' -and $_.FullName -notin @($exe.FullName, $helper.FullName)) -or
            $_.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)
    }
    if ($bad) { throw 'Unexpected user data, runtime or external content in installer payload' }
    $small = Join-Path $stage 'small.png'
    Export-SetupIcon $small
    $options = @('/Qp',"/DAppVersion=$version","/DPayload=$payload","/DHeaderIcon=$small","/O$stage",'/FSetup')
    & $iscc @options (Join-Path $PSScriptRoot 'setup/FrameCommander.iss')
    if ($LASTEXITCODE) { throw "ISCC failed ($LASTEXITCODE)" }
    New-SetupPackage -Stage $stage -Name $baseName -Version $version
    $target = Join-Path $out "$baseName.exe"
    Copy-Item -LiteralPath (Join-Path $stage "$baseName.exe") -Destination $target -Force
    Get-Item -LiteralPath $target | Select-Object FullName,Length
    "SHA-256  $((Get-FileHash -LiteralPath $target).Hash)"
} finally {
    if (Test-Path -LiteralPath $stage) {
        $resolved = (Resolve-Path -LiteralPath $stage).Path
        if ((Split-Path -Parent $resolved) -eq $work -and (Split-Path -Leaf $resolved) -match '^[0-9a-f]{32}$') {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
