[CmdletBinding()]
param(
    [string]$AcadRoot = '',
    [string]$Python = 'python',
    [switch]$TestsOnly,
    [switch]$CompileOnly
)
$ErrorActionPreference = 'Stop'
if ($CompileOnly -and $TestsOnly) { throw 'Choose either CompileOnly or TestsOnly.' }
if ($PSScriptRoot.Length -gt 80) {
    Write-Warning 'Some .NET Framework restore tests may hit the Windows path limit. Use a short source path, e.g. C:\src\PlotNib.'
}
function Get-PlotNibInputReceipt {
    $files = @('build.ps1','install.ps1','PackageContents.xml','tests/bridge/demo.json','tests/design/project.json',
        'tests/office/layouts.py','tests/office/pack.py','tools/set-comments/handoff.json')
    foreach ($part in 'src','web') {
        foreach ($item in Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot $part) -File -Recurse) {
            if ($item.FullName -notmatch '[\\/]__pycache__[\\/]' -and $item.Extension -notin @('.pyc','.html')) {
                $files += $item.FullName.Substring($PSScriptRoot.Length+1).Replace('\','/')
            }
        }
    }
    foreach ($path in ($files | Sort-Object)) {
        (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot $path) -Algorithm SHA256).Hash + '  ' + $path
    }
}
if (-not $TestsOnly) { $inputReceipt = @(Get-PlotNibInputReceipt) }
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $fx 'csc.exe'
if (-not (Test-Path -LiteralPath $csc -PathType Leaf)) { throw 'The .NET Framework 4.x x64 compiler is required.' }
$outDir = Join-Path $PSScriptRoot 'build'
[void][IO.Directory]::CreateDirectory($outDir)
# Keep the nested .NET worktree fixtures below legacy Windows path limits.
# Never leave a caller's process pointing at this project's build folder.
$originalTmp, $originalTemp = $env:TMP, $env:TEMP
try {
if ([IO.Path]::GetTempPath().Length -gt $outDir.Length) {
    $env:TMP = $outDir
    $env:TEMP = $outDir
}
$argsCommon = @('/nologo','/codepage:65001','/utf8output','/optimize+','/platform:x64','/reference:System.Runtime.Serialization.dll','/reference:System.Xml.Linq.dll')
if (-not $CompileOnly) {
$navTest = Join-Path $outDir 'NavQueryTests.exe'
& $csc @argsCommon /target:exe "/out:$navTest" "$PSScriptRoot\src\NavQuery.cs" "$PSScriptRoot\tests\NavQueryTests.cs"
if ($LASTEXITCODE) { throw 'Navigation tests could not be compiled.' }
& $navTest
if ($LASTEXITCODE) { throw 'Navigation tests failed.' }
$test = Join-Path $outDir 'HistoryTests.exe'
& $csc @argsCommon /target:exe "/out:$test" "$PSScriptRoot\src\History.cs" "$PSScriptRoot\src\Proposal.cs" "$PSScriptRoot\src\Changes.cs" "$PSScriptRoot\src\Journal.cs" "$PSScriptRoot\src\Ledger.cs" "$PSScriptRoot\tests\HistoryTests.cs"
if ($LASTEXITCODE) { throw 'Tests could not be compiled.' }
& $test
if ($LASTEXITCODE) { throw 'Tests failed.' }
$clockTest = Join-Path $outDir 'ClockTests.exe'
& $csc @argsCommon /target:exe "/out:$clockTest" "$PSScriptRoot\src\History.cs" "$PSScriptRoot\src\Proposal.cs" "$PSScriptRoot\src\Changes.cs" "$PSScriptRoot\src\Journal.cs" "$PSScriptRoot\src\Ledger.cs" "$PSScriptRoot\src\CollaborationTime.cs" "$PSScriptRoot\tests\ClockTests.cs"
if ($LASTEXITCODE) { throw 'Clock tests could not be compiled.' }
& $clockTest
if ($LASTEXITCODE) { throw 'Clock tests failed.' }
$projectTest = Join-Path $outDir 'ProjectTests.exe'
$projectFiles = foreach ($name in 'History','Changes','Journal','Ledger','Project','ProjectRestore','Worktrees','ObjectLinks','InheritedLinks') { Join-Path $PSScriptRoot "src\$name.cs" }
& $csc @argsCommon /target:exe "/out:$projectTest" @projectFiles "$PSScriptRoot\tests\ProjectTests.cs"
if ($LASTEXITCODE) { throw 'Project tests could not be compiled.' }
& $projectTest
if ($LASTEXITCODE) { throw 'Project tests failed.' }
$reviewFiles = $projectFiles + @("$PSScriptRoot\src\WindowMatching.cs","$PSScriptRoot\src\WindowReviewModel.cs","$PSScriptRoot\src\WindowReviewSession.cs")
$trialFiles = $projectFiles + @("$PSScriptRoot\src\Proposal.cs","$PSScriptRoot\src\TrialPlan.cs")
$tests = [ordered]@{
    'trial\TrialPlanTests' = $trialFiles
    'office\FurnitureTests' = @("$PSScriptRoot\src\History.cs","$PSScriptRoot\src\Proposal.cs","$PSScriptRoot\src\FurnitureSelection.cs")
    'trial\TrialStoreTests' = $trialFiles + @("$PSScriptRoot\src\TrialStore.cs")
    'trial\audit\TrialAudit' = $trialFiles + @("$PSScriptRoot\src\TrialStore.cs")
    'trial\audit\ReceiveAudit' = $projectFiles
    'WindowMatchingTests' = @("$PSScriptRoot\src\WindowMatching.cs")
    'ObjectLinksTests' = $projectFiles
    'links\InheritanceTrial' = $projectFiles
    'links\LinkProcessTests' = $projectFiles
    'links\SnapshotRaceTests' = $reviewFiles
    'evidence\RegistrationTests' = $reviewFiles
    'WindowReviewTests' = $reviewFiles
}
foreach ($key in $tests.Keys) {
    $bin = Join-Path $outDir ((Split-Path -Leaf $key) + '.exe')
    $files = $tests[$key]
    & $csc @argsCommon /target:exe "/out:$bin" @files "$PSScriptRoot\tests\$key.cs"
    if ($LASTEXITCODE) { throw "$key could not be compiled." }
    & $bin
    if ($LASTEXITCODE) { throw "$key failed." }
}
}
} finally {
    $env:TMP = $originalTmp
    $env:TEMP = $originalTemp
}
if ($TestsOnly) { return }
if (-not $AcadRoot) {
    $found = Get-ItemProperty 'HKLM:\Software\Autodesk\AutoCAD\R24.3\ACAD-*' -ErrorAction SilentlyContinue | Where-Object { $_.AcadLocation } | Select-Object -ExpandProperty AcadLocation -First 1
    if ($found) { $AcadRoot = $found } else { $AcadRoot = Join-Path $env:ProgramFiles 'Autodesk\AutoCAD 2024' }
}
$references = @('/reference:System.Drawing.dll','/reference:System.Windows.Forms.dll','/reference:System.Security.dll')
foreach ($lib in 'WindowsBase','PresentationCore','PresentationFramework') { $references += "/reference:$fx\WPF\$lib.dll" }
foreach ($lib in 'acdbmgd','accoremgd','acmgd') {
    $path = Join-Path $AcadRoot "$lib.dll"
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing $path. Pass -AcadRoot for AutoCAD 2024." }
    $references += "/reference:$path"
}
$bundle = Join-Path $outDir 'PlotNib.bundle'
$package = ([xml](Get-Content -LiteralPath "$PSScriptRoot\PackageContents.xml" -Raw -Encoding UTF8)).ApplicationPackage
$folder = 'Contents\v' + ([version]$package.AppVersion).ToString()
if ($package.Components.ComponentEntry.ModuleName -ne ('./' + $folder.Replace('\','/') + '/PlotNib.dll')) { throw 'Unexpected DLL path.' }
$dest = Join-Path $bundle $folder
[void][IO.Directory]::CreateDirectory($dest)
& $Python -I -B -X utf8 "$PSScriptRoot\tests\office\pack.py" --out "$outDir\office.bin"
if ($LASTEXITCODE) { throw 'Office drawing data generation failed.' }
& $Python -I -B -X utf8 "$PSScriptRoot\web\office.py" "$outDir\office-start.html" --data "$outDir\office.bin"
if ($LASTEXITCODE) { throw 'Office page generation failed.' }
& $Python -I -B -X utf8 "$PSScriptRoot\web\bundle.py" "$dest\collaborate.html"
if ($LASTEXITCODE) { throw 'Offline page build failed.' }
& $Python -I -B -X utf8 "$PSScriptRoot\web\set-view.py" "$outDir\set-view.html"
if ($LASTEXITCODE) { throw 'Sheet set review template generation failed.' }
& $Python -I -B -X utf8 "$PSScriptRoot\web\set-view.py" "$outDir\first-steps.html" --tutorial
if ($LASTEXITCODE) { throw 'Five-sheet first run generation failed.' }
& $Python -I -B -X utf8 "$PSScriptRoot\web\concept.py" $outDir
if ($LASTEXITCODE) { throw 'Visual design data generation failed.' }
$variants = foreach ($index in 0..11) {
    if ($index -ne 4) { "/resource:$outDir\concept-$index.bin,PlotNib.Concept$index" }
}
& $csc @argsCommon @references @variants /target:library "/resource:$outDir\concept.html,PlotNib.ConceptPage" "/resource:$outDir\office.bin,PlotNib.OfficeData" "/resource:$outDir\office-start.html,PlotNib.OfficePage" "/resource:$dest\collaborate.html,PlotNib.ReviewPage" "/resource:$PSScriptRoot\web\axis-review.template,PlotNib.AxisReview" "/resource:$outDir\set-view.html,PlotNib.SetView" "/out:$dest\PlotNib.dll" "$PSScriptRoot\src\*.cs"
if ($LASTEXITCODE) { throw 'AutoCAD add-in compilation failed.' }
& $Python -I -B -X utf8 "$PSScriptRoot\web\bundle.py" "$outDir\window-review-demo.html" --demo
if ($LASTEXITCODE) { throw 'Synthetic review page build failed.' }
Copy-Item -LiteralPath "$PSScriptRoot\PackageContents.xml" -Destination $bundle -Force
Copy-Item -LiteralPath "$PSScriptRoot\install.ps1" -Destination $outDir -Force
$hashes = foreach ($rel in 'PackageContents.xml',"$folder\PlotNib.dll","$folder\collaborate.html") {
    (Get-FileHash -LiteralPath (Join-Path $bundle $rel) -Algorithm SHA256).Hash + '  ' + $rel
}
if (Compare-Object -ReferenceObject $inputReceipt -DifferenceObject @(Get-PlotNibInputReceipt) -CaseSensitive) {
    throw 'Inputs changed during compilation. Review changes and rebuild.'
}
[IO.File]::WriteAllLines("$outDir\bundle.sha256",[string[]]$hashes)
$inputReceipt += (Get-FileHash -LiteralPath "$outDir\bundle.sha256" -Algorithm SHA256).Hash + '  build/bundle.sha256'
[IO.File]::WriteAllLines("$outDir\inputs.sha256",[string[]]$inputReceipt)
Write-Output "Built $bundle"
