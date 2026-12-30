[CmdletBinding()]
param([string]$Python = 'python')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$out = Join-Path $root 'build'
[void][IO.Directory]::CreateDirectory($out)
$report = Join-Path $out 'regression.json'
$results = [ordered]@{started = [DateTime]::UtcNow.ToString('o'); status = 'running'; suites = @()}
function Write-RegressionStatus {
    $json = $results | ConvertTo-Json -Depth 5
    [IO.File]::WriteAllText($report,$json,[Text.UTF8Encoding]::new($false))
}
function Get-RegressionFiles {
    $paths = @('build.ps1','install.ps1','PackageContents.xml')
    foreach ($dir in 'src','web','tests','tools','examples') {
        foreach ($file in Get-ChildItem -LiteralPath (Join-Path $root $dir) -File -Recurse) {
            if ($file.Extension -in '.cs','.json','.py','.js','.cjs','.ps1','.css','.txt','.template','.GPLv3') {
                $paths += $file.FullName.Substring($root.Length+1).Replace('\','/')
            }
        }
    }
    foreach ($relative in ($paths | Sort-Object)) {
        (Get-FileHash -LiteralPath (Join-Path $root $relative) -Algorithm SHA256).Hash + '  ' + $relative
    }
}
function Invoke-RegressionSuite([string]$Name, [scriptblock]$Run) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $state = 'failed'
    try {
        Write-Host "== $Name =="
        & $Run
        if ($LASTEXITCODE -ne 0) {throw "$Name returned $LASTEXITCODE"}
        $state = 'passed'
    } finally {
        $results.suites += [ordered]@{name=$Name;status=$state;ms=$timer.ElapsedMilliseconds}
        Write-RegressionStatus
    }
}
$oldTemp = $env:TEMP
$oldTmp = $env:TMP
try {
    Write-RegressionStatus
    # The index round trip uses both Python bindings and SQLite's optional
    # serialization API. Fail before the slower .NET checks on unsupported hosts.
    $preflight = @'
import sys
if sys.version_info < (3, 11):
    raise SystemExit('Full regression requires Python 3.11+ with SQLite serialization. Set -Python to the interpreter path.')
import sqlite3
if not all(hasattr(sqlite3.Connection, method) for method in ('serialize', 'deserialize')):
    raise SystemExit('SQLite serialization is unavailable. Set -Python to a Python 3.11+ build with SQLite serialization.')
with sqlite3.connect(':memory:') as probe:
    probe.execute('CREATE TABLE probe(x)')
    probe.deserialize(probe.serialize())
    probe.execute('SELECT x FROM probe')
import os, tempfile
from pathlib import Path
with tempfile.TemporaryDirectory(dir=sys.argv[1], prefix='links-') as work:
    test = Path(work, 'file')
    test.touch()
    try:
        os.link(test, Path(work, 'alias'))
    except OSError as exc:
        raise SystemExit(f'Regression needs temporary hard links in the build folder. Check the filesystem and test environment. {exc}') from exc
print('Regression interpreter: Python', sys.version.split()[0], 'SQLite', sqlite3.sqlite_version)
'@
    & $Python -I -B -X utf8 -c $preflight $out
    if ($LASTEXITCODE -ne 0) { throw 'Regression Python preflight failed. See interpreter diagnostics above.' }
    & node -e "if (parseInt(process.versions.node,10)<20) process.exit(1)"
    if ($LASTEXITCODE -ne 0) { throw 'Full regression requires Node.js 20 or later.' }
    $before = @(Get-RegressionFiles)
    # Keep .NET Framework's generated fixtures under the short, ignored build path.
    $env:TEMP = $out
    $env:TMP = $out
    Invoke-RegressionSuite 'History and projects' { & "$root/build.ps1" -TestsOnly }
    Invoke-RegressionSuite 'Candidate provenance and signing boundaries' { & $Python -I -B -X utf8 "$root/tests/test_qualification.py" }
    Invoke-RegressionSuite 'Live design and revisions' { & $Python -I -B -X utf8 "$root/tests/live_design.py" }
    Invoke-RegressionSuite 'Model sampling and project-specific proposals' { & $Python -I -B -X utf8 "$root/tests/test_sampling.py" }
    Invoke-RegressionSuite 'Compact requests and on-demand references' { & $Python -I -B -X utf8 "$root/tests/test_light.py" }
    Invoke-RegressionSuite 'Course choices, drawing audit and delivery' { & $Python -I -B -X utf8 "$root/tests/test_course.py" }
    Invoke-RegressionSuite 'Live CAD worker boundaries' { & $Python -I -B -X utf8 "$root/tests/live_cad.py" }
    Invoke-RegressionSuite 'Live worktrees and assistant protocol' { & $Python -I -B -X utf8 "$root/tests/live_jobs.py" }
    Invoke-RegressionSuite 'T30 native routing' { & $Python -I -B -X utf8 "$root/tests/test_native_route.py" }
    Invoke-RegressionSuite 'T30 isolated draft adapter' { & $Python -I -B -X utf8 "$root/tests/test_native_build.py" }
    Invoke-RegressionSuite 'T30 native text and dimensions' { & $Python -I -B -X utf8 "$root/tests/test_native_finish.py" }
    Invoke-RegressionSuite 'Read-only axis context' { & $Python -I -B -X utf8 "$root/tests/test_axis_focus.py" }
    Invoke-RegressionSuite 'Core Console temporary redirect recovery' { & $Python -I -B -X utf8 "$root/tests/test_core_console.py" }
    Invoke-RegressionSuite 'Block selection and draft restoration' { & node "$root/tests/set/selection.cjs" }
    Invoke-RegressionSuite 'Studio issue detection and WebMCP adapters' { & node "$root/tests/set/studio.cjs" }
    Invoke-RegressionSuite 'Protected objects and missing geometry by sheet' { & node "$root/tests/set/proxy.cjs" }
    Invoke-RegressionSuite 'DWG preflight, diagnostics and cancellation' { & node --test "$root/tests/decode-ui/test.cjs" }
    Invoke-RegressionSuite 'Offline web review' { & node "$root/tests/page.cjs" }
    Invoke-RegressionSuite 'Window evidence page' { & node "$root/tests/window-page.cjs" }
    Invoke-RegressionSuite 'Review dialog layout' { & "$root/tests/forms/run.ps1" }
    Invoke-RegressionSuite 'Office creation and catalogue dialogs' { & "$root/tests/dialogs/run.ps1" }
    Invoke-RegressionSuite 'Isolated install, upgrade and rollback' { & "$root/tests/installer/run.ps1" }
    Invoke-RegressionSuite 'CAD and browser parameter parity' { & "$root/tests/brief/run.ps1" }
    Invoke-RegressionSuite 'AI parameter exchange' { & $Python -I -B -X utf8 "$root/tests/brief/test_cli.py" }
    Invoke-RegressionSuite 'Multi-drawing trial packaging' { & $Python -I -B -X utf8 "$root/tests/trial/test_cli.py" }
    Invoke-RegressionSuite 'Python and CAD trial interoperability' { & $Python -I -B -X utf8 "$root/tests/trial/interop/check.py" }
    Invoke-RegressionSuite 'Offline trial packaging' { & node "$root/tests/trial/web.cjs" --python $Python }
    Invoke-RegressionSuite 'Read-only CLI and MCP' { & $Python -I -B -X utf8 "$root/tests/bridge/test_bridge.py" }
    Invoke-RegressionSuite 'Requirements and evidence' { & $Python -I -B -X utf8 "$root/tests/design/test_review.py" }
    Invoke-RegressionSuite 'Browser and CLI decision parity' { & node "$root/tests/criteria.cjs" --python $Python }
    Invoke-RegressionSuite 'Rebuildable project index' { & "$root/tests/index/run.ps1" -Python $Python }
    Invoke-RegressionSuite 'DWG fixture error detection' { & $Python -I -B -X utf8 "$root/tests/matching/test_fixture_console.py" }
    Invoke-RegressionSuite 'Native symbol definitions' { & $Python -I -B -X utf8 "$root/tests/office/native_symbols.py" }
    Invoke-RegressionSuite 'Editable dimension chains and block handles' { & $Python -I -B -X utf8 "$root/tests/office/native_sheet.py" }
    Invoke-RegressionSuite 'Office fixture geometry' { & $Python -I -B -X utf8 "$root/tests/office/test_office.py" }
    Invoke-RegressionSuite 'Visual design alternatives' { & $Python -I -B -X utf8 "$root/tests/office/test_concept_layouts.py" }
    Invoke-RegressionSuite 'Visual design handoff and constraints' { & node "$root/tests/office/concept-model.cjs" }
    Invoke-RegressionSuite 'Geometry conflicts across 210 sets' { & $Python -I -B -X utf8 "$root/tests/office/geometry_audit.py" }
    Invoke-RegressionSuite 'Cross-view consistency in five sheets' { & $Python -I -B -X utf8 "$root/tests/office/cross_views.py" }
    Invoke-RegressionSuite 'Measured geometry of teaching sheets' { & $Python -I -B -X utf8 "$root/tests/set/checks.py" }
    Invoke-RegressionSuite 'Read-only sheet comments and cache isolation' { & $Python -I -B -X utf8 "$root/tests/comments/test_comments.py" }
    Invoke-RegressionSuite 'Incremental object and cross-sheet review' { & $Python -I -B -X utf8 "$root/tests/comments/test_delta.py" }
    Invoke-RegressionSuite 'Pinned selection-only packets' { & $Python -I -B -X utf8 "$root/tests/comments/test_selected.py" }
    Invoke-RegressionSuite 'Isolated single assistant workspaces and optional adapters' { & $Python -I -B -X utf8 "$root/tests/assistant/test_prepare.py" }
    Invoke-RegressionSuite 'Portable browser handoff and CLI parity' { & $Python -I -B -X utf8 "$root/tests/assistant/test_handoff.py" }
    Invoke-RegressionSuite 'Selected changes and trial export' { & $Python -I -B -X utf8 "$root/tests/assistant/test_edits.py" }
    Invoke-RegressionSuite 'Review assistant dialog and launcher' { & "$root/tests/assistant/launcher.ps1" -OutParent $out }
    Invoke-RegressionSuite 'Exchange simulations' { & node "$root/examples/speckle-review.cjs" }
    Invoke-RegressionSuite 'Drawing relationships' {
        foreach ($file in 'test_review.py','test_suggest.py') {
            if (-not (Test-Path -LiteralPath "$root/examples/window-review/$file" -PathType Leaf)) {
                throw "Missing required test file $file"
            }
        }
        & $Python -I -B -X utf8 -m unittest discover -s "$root/examples/window-review" -p 'test_*.py' -v
    }
    if (Compare-Object -ReferenceObject $before -DifferenceObject @(Get-RegressionFiles) -CaseSensitive) {
        throw 'Files changed while the tests were running. Repeat the suite with stable inputs.'
    }
    $results.status='passed'
} finally {
    $env:TEMP=$oldTemp
    $env:TMP=$oldTmp
    if ($results.status -ne 'passed') { $results.status='failed' }
    $results.finished=[DateTime]::UtcNow.ToString('o')
    Write-RegressionStatus
}
if ($results.status -eq 'passed') {
    $before += (Get-FileHash -LiteralPath $report -Algorithm SHA256).Hash + '  build/regression.json'
    [IO.File]::WriteAllLines((Join-Path $out 'regression.sha256'),[string[]]$before)
}
