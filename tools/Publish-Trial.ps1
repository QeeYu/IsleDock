param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/releases'),
    [string] $Version = '0.2.1',
    [string] $LocalTaskbarArchive,
    [string] $LocalTaskbarLicense
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw 'Invalid release version.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$job = [IO.Directory]::CreateDirectory((Join-Path $root ('artifacts/publish-work/' + [guid]::NewGuid().ToString('N')))).FullName
$stage = Join-Path $job 'publish'
$project = Join-Path $root 'src/QingzhouDock/QingzhouDock.csproj'
if ([bool]$LocalTaskbarArchive -ne [bool]$LocalTaskbarLicense) { throw 'Provide both the local taskbar archive and its upstream license.' }
dotnet publish $project -c Release -r win-x64 --self-contained true -o $stage --artifacts-path (Join-Path $job 'build') "-p:Version=$Version" -p:DebugType=None -p:DebugSymbols=false
if ($LASTEXITCODE) { throw "Publish failed ($LASTEXITCODE)." }

$deps = Get-Content -Raw -LiteralPath (Join-Path $stage 'IsleDock.deps.json') | ConvertFrom-Json
$licenseDir = [IO.Directory]::CreateDirectory((Join-Path $stage 'licenses')).FullName
$assetFile = Get-ChildItem (Join-Path $job 'build') -Recurse -File -Filter 'project.assets.json' | Select-Object -First 1
$packageFolders = (Get-Content -Raw -LiteralPath $assetFile.FullName | ConvertFrom-Json).packageFolders.PSObject.Properties.Name
foreach ($runtime in @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64')) {
    $package = $deps.libraries.PSObject.Properties.Name | Where-Object { $_ -like "runtimepack.$runtime/*" } | Select-Object -First 1
    if (!$package) { throw "No embedded runtime entry for $runtime." }
    $runtimeVersion = $package.Split('/')[1]
    $pack = $packageFolders | ForEach-Object { Join-Path $_ ($runtime.ToLowerInvariant() + '/' + $runtimeVersion) } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (!$pack) { throw "Missing package notices for $runtime $runtimeVersion." }
    $notices = @(Get-ChildItem -File -LiteralPath $pack | Where-Object Name -Match '^(LICENSE|THIRD.PARTY.NOTICES)(\.TXT)?$')
    if (!$notices) { throw "No license file for $runtime." }
    foreach ($notice in $notices) { Copy-Item -LiteralPath $notice.FullName -Destination (Join-Path $licenseDir ($runtime + '-' + $notice.Name)) }
}
foreach ($name in @('README.md', 'LICENSE', 'THIRD-PARTY.md')) {
    Copy-Item -LiteralPath (Join-Path $root $name) -Destination $stage
}
$brand = [IO.Directory]::CreateDirectory((Join-Path $stage 'src/QingzhouDock/Resources')).FullName
$media = [IO.Directory]::CreateDirectory((Join-Path $stage 'docs/media')).FullName
Copy-Item -LiteralPath (Join-Path $root 'src/QingzhouDock/Resources/IsleDock.svg') -Destination $brand
foreach ($name in @('dock-demo-warm.gif', 'settings.png')) {
    Copy-Item -LiteralPath (Join-Path $root ('docs/media/' + $name)) -Destination $media
}
foreach ($required in @('IsleDock.exe','hostfxr.dll','hostpolicy.dll','coreclr.dll','PresentationFramework.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $stage $required))) { throw "Missing $required." }
}
$zip = Join-Path $out "IsleDock-$Version-win-x64.zip"
if (Test-Path -LiteralPath $zip) { throw "Output already exists: $zip" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
if ($LocalTaskbarArchive) {
    $archive = (Resolve-Path -LiteralPath $LocalTaskbarArchive).Path
    $expectedArchive = '7C0007CC1A1A1F6A3124FEE3551FC3653A301D3162AEBA78ED9ECF4CDD16AEA3'
    $expectedRenderer = 'EE4051D9E1805DC9B940CAA77816423F9CBA31A9F9B5EA51DB840405D365D19C'
    if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne $expectedArchive) { throw 'Unexpected upstream renderer archive.' }
    $native = [IO.Directory]::CreateDirectory((Join-Path $stage 'taskbar-native')).FullName
    $source = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        $renderer = Join-Path $native 'ExplorerTAP.dll'
        [IO.Compression.ZipFileExtensions]::ExtractToFile($source.GetEntry('ExplorerTAP.dll'), $renderer)
        if ((Get-FileHash -LiteralPath $renderer -Algorithm SHA256).Hash -ne $expectedRenderer) { throw 'Unexpected ExplorerTAP binary.' }
    }
    finally { $source.Dispose() }
    Copy-Item -LiteralPath $LocalTaskbarLicense -Destination (Join-Path $licenseDir 'TranslucentTB-2026.4-GPL-3.0.md')
    Set-Content -LiteralPath (Join-Path $native 'NOTICE.txt') -Encoding ascii -Value @(
        'ExplorerTAP.dll is the unmodified renderer from TranslucentTB 2026.4.'
        'Copyright (c) the TranslucentTB contributors. License: GPL-3.0. See the licenses folder.'
        'Upstream source: https://github.com/TranslucentTB/TranslucentTB/tree/2026.4'
        'The corresponding upstream source archive (TranslucentTB-2026.4-source.zip) is available alongside the IsleDock Windows package.'
        'IsleDock source and the third-party license terms: https://github.com/QeeYu/IsleDock/releases/tag/v' + $Version
    )
}
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath ($zip + '.sha256') -Value ($digest + '  ' + [IO.Path]::GetFileName($zip)) -Encoding ascii
Get-Item -LiteralPath $zip
