param([switch]$Render)
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'src'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$folder = Join-Path ([IO.Path]::GetTempPath()) ('dwg-forms-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
[void](New-Item -ItemType Directory -Path $folder -ErrorAction Stop)
$exe = Join-Path $folder 'LayoutTests.exe'
$files = foreach ($name in 'History','WindowMatching','WindowReviewModel','WindowUI','DialogLayout') {
    Join-Path $src "$name.cs"
}
# Some report fields are assigned only by the host session, excluded from this test.
& $compiler /nologo /nowarn:0649 /platform:x64 /optimize+ /codepage:65001 /utf8output /target:exe "/out:$exe" /reference:System.Runtime.Serialization.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll @files (Join-Path $PSScriptRoot 'LayoutTests.cs')
if ($LASTEXITCODE -ne 0) { throw 'Forms compilation failed.' }
if ($Render) { & $exe --render } else { & $exe }
if ($LASTEXITCODE -ne 0) { throw 'Hidden WinForms regression failed.' }
