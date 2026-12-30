#requires -Version 5.1
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$OutParent,
    [switch]$Draw
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..')).Path
$source = Join-Path $root 'tools\assistant\Launcher.cs'
$tests = Join-Path $PSScriptRoot 'LauncherTests.cs'
$probe = Join-Path $PSScriptRoot 'LauncherProbe.cs'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw 'Requires the x64 .NET Framework C# compiler.' }
if (-not (Test-Path -LiteralPath $OutParent -PathType Container)) { throw 'Choose an existing local test folder.' }
$parent = (Resolve-Path -LiteralPath $OutParent).Path
$name = 'launcher-' + [guid]::NewGuid().ToString('N').Substring(0, 10)
$out = (New-Item -ItemType Directory -Path (Join-Path $parent $name)).FullName
$exe = Join-Path $out 'PlotNibAssistant.exe'
$runner = Join-Path $out 'LauncherTests.exe'
$refs = @('/nologo', '/codepage:65001', '/utf8output', '/optimize+', '/platform:x64',
    '/reference:System.Runtime.Serialization.dll', '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll')
& $csc @refs /target:winexe "/out:$exe" $source
if ($LASTEXITCODE) { throw 'Failed to compile the launcher.' }
& $csc @refs /target:exe /main:PlotNib.Assistant.LauncherTests "/out:$runner" $source $tests
if ($LASTEXITCODE) { throw 'Failed to compile launcher tests.' }
# Check the unpacked-package probe also builds. Running it requires a separate trusted kit.
& $csc @refs /target:exe "/out:$out\LauncherProbe.exe" $probe
if ($LASTEXITCODE) { throw 'Failed to compile the portable launcher probe.' }
if ($Draw) { & $runner $out --draw } else { & $runner $out }
if ($LASTEXITCODE) { throw 'Launcher tests failed.' }
Write-Output ("Compiled " + (Get-Item -LiteralPath $exe).Length + " bytes in " + $out)
