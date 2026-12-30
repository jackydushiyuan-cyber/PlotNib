[CmdletBinding()]
param(
    [string]$OutParent = [IO.Path]::GetTempPath(),
    [switch]$Stress,
    [switch]$MakeFixtures,
    [string]$Python = 'python',
    [string]$AcadRoot,
    [string]$Template
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$parent = (Resolve-Path -LiteralPath $OutParent).Path
$run = Join-Path $parent ('window-tests-' + [Guid]::NewGuid().ToString('N').Substring(0,10))
[void][IO.Directory]::CreateDirectory($run)
Write-Output "Test directory $run"
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$flags = @('/nologo','/codepage:65001','/utf8output','/langversion:5','/warnaserror',
           '/optimize+','/platform:x64','/target:exe')
$core = Join-Path $project 'src\WindowMatching.cs'
$unit = Join-Path $run 'WindowMatchingTests.exe'
$obs = Join-Path $run 'ObservationChecks.exe'
& $csc @flags "/out:$unit" $core "$project\tests\WindowMatchingTests.cs"
if ($LASTEXITCODE) { throw 'Window matching tests did not compile.' }
if ($Stress) { & $unit --stress } else { & $unit }
if ($LASTEXITCODE) { throw 'Window matching tests failed.' }
& $csc @flags "/out:$obs" /reference:System.Web.Extensions.dll $core "$PSScriptRoot\ObservationChecks.cs"
if ($LASTEXITCODE) { throw 'Observation replay did not compile.' }
& $obs "$project\examples\window-review\observations.json"
if ($LASTEXITCODE) { throw 'Observation replay failed.' }
if ($MakeFixtures) {
    if (-not $AcadRoot -or -not $Template) { throw 'Pass -AcadRoot and -Template with -MakeFixtures.' }
    & $Python -I -B -X utf8 "$PSScriptRoot\test_fixture_console.py"
    if ($LASTEXITCODE) { throw 'Console transcript checks failed.' }
    & $Python -I -B -X utf8 "$PSScriptRoot\make_fixtures.py" --acad-root $AcadRoot --template $Template --out-parent $run
    if ($LASTEXITCODE) { throw 'Drawing generator failed.' }
    $outputs = @(Get-ChildItem -LiteralPath $run -Directory -Filter 'dtwin-*')
    if ($outputs.Count -ne 1) { throw 'Missing isolated fixtures directory.' }
    $manifest = Join-Path $outputs[0].FullName 'fixtures.json'
    $book = Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json
    $left = $book.samples.'base/plan'.firstHandle
    $right = $book.samples.'base/front'.firstHandle
    if (-not $left -or -not $right -or $book.samples.'duplicate/plan'.firstHandle -or
        $book.samples.'duplicate/plan'.firstCandidates.Count -ne 2) {throw 'Invalid fixture handles.'}
    foreach ($mode in 'base','duplicate','conflict') {
        foreach ($sheet in 'plan','front') {
            $key = "$mode/$sheet"
            $path = Join-Path $outputs[0].FullName "$key.dwg"
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $book.samples.$key.sha256) {
                throw "Fixture hash mismatch at $key"
            }
        }
    }
    Write-Output "PASS fixture manifest $manifest"
    Write-Output "First plan handle $left, first front handle $right"
}
Write-Output 'PASS window-matching suite'
