# Run only inside the newly materialized candidate ZIP in our private scratch root.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Package)
$ErrorActionPreference = 'Stop'
$pkg = (Get-Item -LiteralPath $Package).FullName
$box = (Get-Item -LiteralPath $pkg).Parent
if ($box.Name -notmatch '^pn-[a-z0-9_-]+$' -or $pkg -cne (Join-Path $box.FullName 'cad') -or
    $box.FullName.StartsWith('\\')) { throw 'Expected a fresh qualification tree.' }
for ($dir = [IO.DirectoryInfo]::new($pkg); $dir; $dir = $dir.Parent) {
    if (($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $dir.FullName -eq [Environment]::GetFolderPath('ApplicationData')) { throw 'Unsafe test path.' }
}
$source = [IO.File]::ReadAllText((Join-Path $pkg 'install.ps1'))
$lookup = "[Environment]::GetFolderPath('ApplicationData')"
if ([regex]::Matches($source,[regex]::Escape($lookup)).Count -ne 1) { throw 'Review installer path lookup.' }
$source = $source.Replace($lookup,'(Join-Path $PSScriptRoot ''Sandbox'')')
if ($source -match '(?i)AppData|ApplicationData|GetFolderPath|UserProfile') { throw 'Unexpected host profile reference.' }
$file = Join-Path $pkg 'test-install.ps1'
$homeDir = Join-Path $pkg 'Sandbox'
if ((Test-Path -LiteralPath $homeDir) -or (Test-Path -LiteralPath $file)) { throw 'Refusing to reuse a test directory.' }
[IO.File]::WriteAllText($file, $source)
$parent = Join-Path $homeDir 'Autodesk\ApplicationPlugins'
$target = Join-Path $parent 'PlotNib.bundle'
function Confirm-PackageBytes([string]$Folder) {
    $lines = @(Get-Content -LiteralPath (Join-Path $pkg 'bundle.sha256') -Encoding utf8)
    if ($lines.Count -ne 3) { throw 'Missing package digest.' }
    foreach ($line in $lines) {
        $hash,$rel = $line -split '  ',2
        if ($rel -notmatch '^(PackageContents\.xml|Contents\\v\d+\.\d+\.\d+\\(PlotNib\.dll|collaborate\.html))$' -or
            (Get-FileHash -LiteralPath (Join-Path $Folder $rel)).Hash -ne $hash) { throw 'Installed artifact mismatch.' }
    }
}
& $file -WhatIf
if (Test-Path -LiteralPath $homeDir) { throw 'Preview changed files.' }
& $file
& $file
Confirm-PackageBytes $target
$disabled = Join-Path $homeDir 'offline'
[IO.Directory]::Move($target,$disabled)
if (Test-Path -LiteralPath $target) { throw 'Bundle remained active.' }
Confirm-PackageBytes $disabled
[IO.Directory]::Move($disabled,$target)
Confirm-PackageBytes $target
$old = Join-Path $box.FullName 'previous'
if (Test-Path -LiteralPath $old) {
    [IO.Directory]::Move($target,(Join-Path $homeDir 'first'))
    [IO.Directory]::Move($old,$target)
    & $file -Update
    Confirm-PackageBytes $target
    $backups = @(Get-ChildItem -LiteralPath $parent -Directory -Filter 'PlotNib.backup-*')
    if ($backups.Count -ne 1) { throw 'Expected one backup.' }
    [IO.Directory]::Move($target,(Join-Path $homeDir 'second'))
    [IO.Directory]::Move($backups[0].FullName,$target)
    Write-Output 'PASS previous restored'
}
Write-Output 'PASS real package'
