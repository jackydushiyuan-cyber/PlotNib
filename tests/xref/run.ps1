param([string]$AcadRoot = "$env:ProgramFiles\Autodesk\AutoCAD 2024",[switch]$WithJunction)
$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$refs = foreach ($lib in 'acdbmgd','accoremgd','acmgd') { "/reference:$AcadRoot\$lib.dll" }
$run = Join-Path $PSScriptRoot ('run-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $run 'drawing'
$other = Join-Path $run 'other'
$linked = Join-Path $root 'linked'
$exe = Join-Path $run 'XrefTests.exe'
$null = New-Item -ItemType Directory -Path $run
try {
    & $csc /nologo /codepage:65001 /utf8output /langversion:5 /platform:x64 /target:exe @refs "/out:$exe" "$PSScriptRoot\..\..\src\XrefAudit.cs" "$PSScriptRoot\XrefTests.cs"
    if ($LASTEXITCODE) { throw 'Compilation failed.' }
    $leaf = Join-Path $root (([char]0x53c2).ToString() + [char]0x7167 + ' A')
    $null = New-Item -ItemType Directory -Path $root,$other,$leaf
    [IO.File]::WriteAllText("$leaf\leaf.dwg",'abc')
    [IO.File]::WriteAllText("$root\middle.dwg",'middle')
    [IO.File]::WriteAllText("$other\other.dwg",'other')
    [IO.File]::WriteAllText("$other\hard.dwg",'hard')
    $null = New-Item -ItemType HardLink -Path "$root\hard.dwg" -Target "$other\hard.dwg"
    if ($WithJunction) {
        $null = New-Item -ItemType Junction -Path $linked -Target $other
        if (-not (Test-Path -LiteralPath "$linked\other.dwg")) { throw 'Junction fixture failed.' }
    } else { Write-Output 'Junction case skipped. Use -WithJunction on a supported filesystem.' }
    & $exe $root $WithJunction.IsPresent
    if ($LASTEXITCODE) { throw 'Xref checks failed.' }
} finally {
    if ((Resolve-Path -LiteralPath $run).ProviderPath -ne $run -or (Split-Path -Parent $run) -ne $PSScriptRoot) { throw 'Unexpected test path.' }
    if (Test-Path -LiteralPath $linked) {
        $j = Get-Item -LiteralPath $linked
        if ($j.FullName -ne $linked -or $j.LinkType -ne 'Junction' -or $j.Target[0] -ne $other) { throw 'Unexpected link.' }
        [IO.Directory]::Delete($linked)
    }
    Remove-Item -LiteralPath $run -Recurse -Force
}
