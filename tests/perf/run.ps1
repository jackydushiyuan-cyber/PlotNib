[CmdletBinding()]
param(
    [string]$OutParent = [IO.Path]::GetTempPath(),
    [ValidateRange(1,20)][int]$Rounds = 5,
    [switch]$FaultsOnly
)
$ErrorActionPreference = 'Stop'
$plugin = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$parent = (Get-Item -LiteralPath $OutParent -ErrorAction Stop)
if (-not $parent.PSIsContainer -or $parent.PSProvider.Name -ne 'FileSystem' -or $parent.FullName.StartsWith('\\')) {
    throw 'Select an existing local test directory.'
}
$work = Join-Path $parent.FullName ('history-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
if ($work.Length -gt 95) {throw 'Use -OutParent with a shorter local test directory.'}
[void](New-Item -ItemType Directory -Path $work)
Write-Host "Isolated byte fixtures only, never open these files in CAD. Output directory $work"
$exe = Join-Path $work 'HistoryWorkload.exe'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$inputs = foreach ($name in 'History','Changes','Journal','Ledger','Project','ProjectRestore','Worktrees','ObjectLinks','InheritedLinks') {
    Join-Path $plugin "src\$name.cs"
}
$inputs += Join-Path $PSScriptRoot 'HistoryWorkload.cs'
$oldTemp=$env:TEMP
$oldTmp=$env:TMP
try {
    $env:TEMP=$work
    $env:TMP=$work
    & $compiler /nologo /codepage:65001 /utf8output /optimize+ /platform:x64 /target:exe /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll "/out:$exe" @inputs
    if ($LASTEXITCODE) {throw 'Failed to compile the isolated history executable.'}
    & $exe faults | Tee-Object -FilePath (Join-Path $work 'faults.txt')
    if ($LASTEXITCODE) {throw 'History fault checks failed.'}
    if ($FaultsOnly) {return}
    & $exe generate | Tee-Object -FilePath (Join-Path $work 'setup.txt')
    if ($LASTEXITCODE) {throw 'Synthetic fixture generation failed.'}
    $log = Join-Path $work 'measurements.txt'
    & $exe measure $Rounds | Tee-Object -FilePath $log
    if ($LASTEXITCODE) {throw 'History measurements failed.'}
    $records = foreach ($line in Get-Content -LiteralPath $log) {
        if ($line -notmatch '^CHECK ([a-z]+) round=([0-9]+) ') {throw 'Unexpected output.'}
        $row = [ordered]@{sample=$Matches[1]}
        foreach ($entry in [regex]::Matches($line, '([A-Za-z]+[0-9]*)=([0-9.]+)')) {
            $row[$entry.Groups[1].Value] = $entry.Groups[2].Value
        }
        [pscustomobject]$row
    }
    if ($records.Count -ne 4*($Rounds+1)) {throw 'Missing timing samples.'}
    $options=@{}
    if ($PSVersionTable.PSVersion.Major -lt 6) {$options['NoTypeInformation']=$true}
    $records | Export-Csv @options -Encoding UTF8 -LiteralPath (Join-Path $work 'measurements.csv')
    foreach ($group in $records | Group-Object sample) {
        $ms = @($group.Group | Where-Object {[int]$_.round -gt 0} | ForEach-Object {
            [double]::Parse($_.ms,[Globalization.CultureInfo]::InvariantCulture)
        } | Sort-Object)
        $median = ($ms[[int][Math]::Floor(($Rounds-1)/2)] + $ms[[int][Math]::Floor($Rounds/2)])/2
        Write-Host "$($group.Name) warm median $median ms"
    }
} finally {
    $env:TEMP=$oldTemp
    $env:TMP=$oldTmp
}
