[CmdletBinding()]
param(
    [string] $FixtureRoot = (Join-Path $PSScriptRoot '.fixture')
)

$ErrorActionPreference = 'Stop'
$run = Join-Path $FixtureRoot ('menu-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
$source = Join-Path $run 'Source'
$destination = Join-Path $run 'Destination'
New-Item -ItemType Directory -Path $source, $destination -Force | Out-Null

$shortcutFile = Join-Path $source ('QingzhouProbe-' + (Split-Path $run -Leaf) + '.lnk')
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutFile)
$shortcut.TargetPath = Join-Path $env:WINDIR 'System32\notepad.exe'
$shortcut.WorkingDirectory = $source
$shortcut.Description = 'Synthetic Qingzhou menu probe fixture'
$shortcut.Save()

[pscustomobject]@{
    Source = $source
    Destination = $destination
    Shortcut = $shortcutFile
    Target = $shortcut.TargetPath
}
