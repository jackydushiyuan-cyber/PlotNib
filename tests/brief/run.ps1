[CmdletBinding()]
param([string]$OutParent = [IO.Path]::GetTempPath())
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$parent = (Resolve-Path -LiteralPath $OutParent).Path
$folder = Join-Path $parent ('office-brief-' + [Guid]::NewGuid().ToString('N').Substring(0,10))
[void][IO.Directory]::CreateDirectory($folder)
$probe = Join-Path $folder 'BriefProbe.exe'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $csc /nologo /codepage:65001 /utf8output /optimize+ /platform:x64 /langversion:5 /warnaserror /target:exe "/out:$probe" "$root\src\OfficeBrief.cs" "$PSScriptRoot\BriefProbe.cs"
if ($LASTEXITCODE -ne 0) { throw 'Could not compile the isolated office parameter test.' }
& node "$PSScriptRoot\brief.cjs" --probe $probe
if ($LASTEXITCODE -ne 0) { throw 'Office parameters failed the browser/C# cross-check.' }
