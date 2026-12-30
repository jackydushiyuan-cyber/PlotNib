param([string]$Python = 'python')
$ErrorActionPreference = 'Stop'
$plugin = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$tools = Join-Path $plugin 'tools\project-index'
$exporter = & (Join-Path $tools 'build.ps1')
$dir = Split-Path -Parent $exporter
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /codepage:65001 /utf8output /platform:x64 /target:exe "/reference:$exporter" "/out:$dir\Fixture.exe" (Join-Path $PSScriptRoot 'Fixture.cs')
if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed' }
& "$dir\Fixture.exe"
if ($LASTEXITCODE -ne 0) { throw 'Fixture generation failed' }
& $Python -I -B -X utf8 (Join-Path $PSScriptRoot 'check.py') $dir
if ($LASTEXITCODE -ne 0) { throw 'Index tests failed' }
