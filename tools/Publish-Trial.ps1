param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/releases'),
    [string] $Version = '0.2.0'
)
$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+(-[a-zA-Z0-9.-]+)?$') { throw 'Invalid release version.' }
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$out = [IO.Directory]::CreateDirectory($OutputDirectory).FullName
$job = [IO.Directory]::CreateDirectory((Join-Path $root ('artifacts/publish-work/' + [guid]::NewGuid().ToString('N')))).FullName
$stage = Join-Path $job 'publish'
$project = Join-Path $root 'src/QingzhouDock/QingzhouDock.csproj'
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
Copy-Item -LiteralPath (Join-Path $root 'src/QingzhouDock/Resources/IsleDock.svg') -Destination $stage
foreach ($required in @('IsleDock.exe','hostfxr.dll','hostpolicy.dll','coreclr.dll','PresentationFramework.dll')) {
    if (!(Test-Path -LiteralPath (Join-Path $stage $required))) { throw "Missing $required." }
}
$zip = Join-Path $out "IsleDock-$Version-win-x64.zip"
if (Test-Path -LiteralPath $zip) { throw "Output already exists: $zip" }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip)
$digest = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath ($zip + '.sha256') -Value ($digest + '  ' + [IO.Path]::GetFileName($zip)) -Encoding ascii
Get-Item -LiteralPath $zip
