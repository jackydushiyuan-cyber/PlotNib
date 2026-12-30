[CmdletBinding(SupportsShouldProcess=$true)]
param([switch]$Update)
$ErrorActionPreference = 'Stop'
# PlotNib keeps the PlotNib identity and path to upgrade in place.
$source = Join-Path $PSScriptRoot 'PlotNib.bundle'
$expected = @(Get-Content -LiteralPath (Join-Path $PSScriptRoot 'bundle.sha256') -Encoding UTF8)
$parent = [IO.Path]::GetFullPath((Join-Path ([Environment]::GetFolderPath('ApplicationData')) 'Autodesk\ApplicationPlugins'))
$target = Join-Path $parent 'PlotNib.bundle'
$xml = 'PackageContents.xml'
$nonce = [Guid]::NewGuid().ToString('N')
function Assert-PlotNibPath([string]$Root,[string]$Relative) {
    $p=$Root
    foreach ($part in @('')+@($Relative -split '\\')) {
        if ($part) {
            if ($part -in ('.','..') -or $part -notmatch '^[a-z0-9_.-]+$') { throw 'Invalid package name.' }
            $p=Join-Path $p $part
        }
        if ((Test-Path -LiteralPath $p) -and ((Get-Item -Force -LiteralPath $p).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Refusing link $p" }
    }
}
function Read-PlotNibFolder([string]$Root) {
    Assert-PlotNibPath $Root $xml
    $pkg=([xml](Get-Content -LiteralPath (Join-Path $Root $xml) -Raw -Encoding UTF8)).ApplicationPackage
    $ver=([version]$pkg.AppVersion).ToString()
    $dir = if ($ver -eq '0.1.0') { 'Contents' } else { 'Contents\v'+$ver }
    if ($pkg.UpgradeCode -ne '{601F3934-6CEC-4B2A-AD09-268D67C1A887}' -or $pkg.Name -ne 'PlotNib' -or
        @($pkg.Components.ComponentEntry).Count -ne 1 -or
        $pkg.Components.ComponentEntry.ModuleName -ne ('./'+$dir.Replace('\','/')+'/PlotNib.dll')) { throw 'Unexpected PlotNib manifest.' }
    return $dir
}
function Get-PlotNibHashes([string]$Root,[string[]]$Paths) {
    foreach ($rel in $Paths) {
        Assert-PlotNibPath $Root $rel
        # Windows PowerShell 5.1 can skip the ProviderPath lookup inside Get-FileHash
        # during -WhatIf. Check the same bytes in both modes using a read-only stream.
        $stream = [IO.File]::OpenRead((Join-Path $Root $rel))
        try {
            (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash + '  ' + $rel
        } finally {
            $stream.Dispose()
        }
    }
}
function Test-PlotNibBuild([string]$Root) {
    if (($expected.Count -ne 3) -or (Compare-Object -ReferenceObject $expected -DifferenceObject @(Get-PlotNibHashes $Root $files))) { throw 'Files differ from bundle.sha256.' }
}
function Copy-PlotNibFiles([string]$From,[string]$To,[string[]]$Paths) {
    foreach ($rel in $Paths) {
        Assert-PlotNibPath $From $rel
        Assert-PlotNibPath $To $rel
        $toFile=Join-Path $To $rel
        [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($toFile))
        [IO.File]::Copy((Join-Path $From $rel),$toFile,$false)
    }
}
$dir=Read-PlotNibFolder $source
if ($dir -eq 'Contents') { throw 'Expected a versioned package.' }
$payload=@("$dir\PlotNib.dll","$dir\collaborate.html")
$files=@($xml)+$payload
Test-PlotNibBuild $source
Assert-PlotNibPath $parent 'PlotNib.bundle'
$backup=$null
if (Test-Path -LiteralPath $target) {
    $previous=Read-PlotNibFolder $target
    if ($previous -eq $dir) {
        Test-PlotNibBuild $target
        Write-Output "This version of PlotNib is already installed at $target"
        return
    }
    if (-not $Update) { throw 'Review the existing version, then use -Update to back it up and upgrade.' }
    if ($previous -ne 'Contents' -and [version]$previous.Substring(10) -ge [version]$dir.Substring(10)) { throw 'Refusing a downgrade.' }
    $old=@($xml,"$previous\PlotNib.dll","$previous\collaborate.html")
    $saved=@(Get-PlotNibHashes $target $old)
    $backup=Join-Path $parent ('PlotNib.backup-'+(Get-Date -Format 'yyyyMMdd-HHmmss')+'-'+$nonce.Substring(0,8))
    Assert-PlotNibPath $target $dir
}
if (-not $PSCmdlet.ShouldProcess($target,'Install PlotNib and preserve the previous active package')) { return }
[void][IO.Directory]::CreateDirectory($parent)
Assert-PlotNibPath $parent 'PlotNib.bundle'
$stage=Join-Path $parent ('PlotNib.pending-'+$nonce)
foreach ($path in @($stage,$target,$backup)) {
    if ($path -and [IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($path)) -ne $parent) { throw 'Invalid package destination.' }
}
if (-not $backup) {
    Copy-PlotNibFiles $source $stage $files
    Test-PlotNibBuild $stage
    [IO.Directory]::Move($stage,$target)
} else {
    # The in-use module stays available to existing drawings. Only the XML is switched.
    Copy-PlotNibFiles $target $backup $old
    if (Compare-Object -ReferenceObject $saved -DifferenceObject @(Get-PlotNibHashes $backup $old)) { throw 'Previous build backup failed verification.' }
    Write-Output "Previous build preserved at $backup"
    $modulePath=Join-Path $target $dir
    if (-not (Test-Path -LiteralPath $modulePath)) {
        Copy-PlotNibFiles (Join-Path $source $dir) $stage @('PlotNib.dll','collaborate.html')
        if ([IO.Path]::GetFullPath($modulePath) -ne "$target\$dir") { throw 'Invalid module destination.' }
        Assert-PlotNibPath $target $dir
        [IO.Directory]::Move($stage,$modulePath)
    }
    foreach ($entry in Get-PlotNibHashes $target $payload) { if ($entry -notin $expected) { throw 'Staged module mismatch.' } }
    $pending=Join-Path $target ('manifest-'+$nonce+'.tmp')
    $active=Join-Path $target $xml
    $fallback=Join-Path $backup 'previous.xml'
    [IO.File]::Copy((Join-Path $source $xml),$pending,$false)
    if (((Get-FileHash -LiteralPath $pending).Hash+'  '+$xml) -notin $expected) { throw 'New manifest mismatch.' }
    if (Compare-Object -ReferenceObject $saved -DifferenceObject @(Get-PlotNibHashes $target $old)) { throw 'Existing installation changed during upgrade.' }
    [IO.File]::Replace($pending,$active,$fallback)
    try { Test-PlotNibBuild $target } catch {
        [IO.File]::Replace($fallback,$active,$pending)
        throw
    }
}
Test-PlotNibBuild $target
Write-Output "PlotNib installed at $target. New AutoCAD 2024 processes will use the new version. Run PLOTNIB."
