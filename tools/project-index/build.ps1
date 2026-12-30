# Windows PowerShell 5.1 / PowerShell 7. No installation. Return one executable path.
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'src'
$files = foreach ($name in 'History','Changes','Journal','Ledger','Project','ProjectRestore','Worktrees','ObjectLinks','InheritedLinks') {
    Join-Path $source "$name.cs"
}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path ([IO.Path]::GetTempPath()) ('dwg-index-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
[void](New-Item -ItemType Directory -Path $out -ErrorAction Stop)
$exe = Join-Path $out 'ProjectIndexExport.exe'
$log = & $compiler /nologo /codepage:65001 /utf8output /optimize+ /platform:x64 /target:exe /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll "/out:$exe" @files (Join-Path $PSScriptRoot 'Export.cs')
if ($LASTEXITCODE -ne 0) { throw ($log -join [Environment]::NewLine) }
Write-Output $exe
