#requires -Version 5.1
# Runs only a redirected copy of install.ps1. No build, AutoCAD or Pester required.
$ErrorActionPreference = 'Stop'
if ([IO.Path]::DirectorySeparatorChar -ne '\') { throw 'Run on Windows.' }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$original = [IO.File]::ReadAllText((Join-Path $repo 'install.ps1'))
$lookup = "[Environment]::GetFolderPath('ApplicationData')"
$swap = '[IO.File]::Replace($pending,$active,$fallback)'
foreach ($marker in $lookup,$swap) {
    if ([regex]::Matches($original,[regex]::Escape($marker)).Count -ne 1) {
        throw 'Installer paths or activation sequence changed. Review the test injection first.'
    }
}
# Both synthetic versions live one level below the fixture. Never fall back to the host.
$redirected = $original.Replace($lookup,'(Join-Path $PSScriptRoot ''..\u'')')
if ($redirected -match '(?i)AppData|ApplicationData|GetFolderPath|UserProfile') {
    throw 'An unredirected profile reference remains.'
}
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$realProfile = [IO.Path]::GetFullPath([Environment]::GetFolderPath('ApplicationData')).TrimEnd('\')
for ($ancestor = [IO.DirectoryInfo]::new($temp); $ancestor; $ancestor=$ancestor.Parent) {
    if ($ancestor.FullName -eq $realProfile -or ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Use a local temporary directory outside the roaming profile, without links.'
    }
}
$box = Join-Path $temp ('dt-ins-' + [Guid]::NewGuid().ToString('N').Substring(0,12))
[void](New-Item -ItemType Directory -Path $box -ErrorAction Stop)
$userRoot = Join-Path $box 'u'
$plugins = Join-Path $userRoot 'Autodesk\ApplicationPlugins'
$bundle = Join-Path $plugins 'PlotNib.bundle'
$checks = 0

function Assert-InstallResult([bool]$Condition,[string]$Message) {
    if (-not $Condition) { throw $Message }
    $script:checks++
}
function Assert-InstallRejected([scriptblock]$Run,[string]$Reason) {
    $errorText = $null
    try { $null = & $Run } catch { $errorText = $_.Exception.Message }
    Assert-InstallResult ($errorText -and $errorText.Contains($Reason)) "Expected '$Reason', got '$errorText'."
}
function New-InstallerFixture([string]$Name,[string]$Version,[switch]$DamageAfterSwitch,[switch]$UseReleaseManifest) {
    $folder = Join-Path $box $Name
    $source = Join-Path $folder 'PlotNib.bundle'
    $dir = "Contents\v$Version"
    [void][IO.Directory]::CreateDirectory((Join-Path $source $dir))
    $manifest = @"
<ApplicationPackage Name="PlotNib" AppVersion="$Version" UpgradeCode="{601F3934-6CEC-4B2A-AD09-268D67C1A887}">
  <Components><ComponentEntry ModuleName="./Contents/v$Version/PlotNib.dll" /></Components>
</ApplicationPackage>
"@
    if ($UseReleaseManifest) {
        $manifest = [IO.File]::ReadAllText((Join-Path $repo 'PackageContents.xml'))
    }
    $inputFiles = [ordered]@{
        'PackageContents.xml' = $manifest
        "$dir\PlotNib.dll" = "Synthetic non-executable module $Version"
        "$dir\collaborate.html" = "<title>Synthetic template $Version</title>"
    }
    $hashes = foreach ($rel in $inputFiles.Keys) {
        $file = Join-Path $source $rel
        [IO.File]::WriteAllText($file,$inputFiles[$rel])
        (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash + '  ' + $rel
    }
    [IO.File]::WriteAllLines((Join-Path $folder 'bundle.sha256'),[string[]]$hashes)
    $copy = $redirected
    if ($DamageAfterSwitch) {
        # Keep the actual try/catch and file replacement intact. Corrupt only the new XML.
        $copy = $copy.Replace($swap,($swap + [Environment]::NewLine + '    [IO.File]::AppendAllText($active,"!fault!")'))
    }
    $scriptFile = Join-Path $folder 'install.ps1'
    [IO.File]::WriteAllText($scriptFile,$copy,[Text.Encoding]::UTF8)
    return $scriptFile
}
function Get-InstallState([string]$Path) {
    $entries = foreach ($item in Get-ChildItem -LiteralPath $Path -Force -Recurse | Sort-Object FullName) {
        $rel = $item.FullName.Substring($Path.Length+1)
        if ($item.PSIsContainer) { "dir $rel" }
        else { (Get-FileHash -LiteralPath $item.FullName).Hash + " $rel" }
    }
    return ($entries -join '|')
}
function Assert-ActiveBuild([string]$Installer,[string]$Root) {
    $source = Join-Path (Split-Path -Parent $Installer) 'PlotNib.bundle'
    $files = @(Get-ChildItem -LiteralPath $source -File -Recurse)
    Assert-InstallResult ($files.Count -eq 3) 'Invalid synthetic package size.'
    foreach ($file in $files) {
        $destination = Join-Path $Root $file.FullName.Substring($source.Length+1)
        Assert-InstallResult ((Get-FileHash -LiteralPath $destination).Hash -eq (Get-FileHash -LiteralPath $file.FullName).Hash) "Wrong file at $destination"
    }
}

try {
    $old = New-InstallerFixture 'v3' '0.3.0'
    $new = New-InstallerFixture 'v4 package' '0.4.0'
    $damaged = New-InstallerFixture 'bad' '0.4.0'
    $fault = New-InstallerFixture 'fault' '0.4.0' -DamageAfterSwitch
    $oldDll = Join-Path $bundle 'Contents\v0.3.0\PlotNib.dll'
    $newDir = Join-Path $bundle 'Contents\v0.4.0'

    & $old -WhatIf
    Assert-InstallResult (-not (Test-Path -LiteralPath $userRoot)) 'WhatIf created a profile.'
    [IO.File]::AppendAllText((Join-Path $box 'bad\PlotNib.bundle\Contents\v0.4.0\PlotNib.dll'),'modified')
    Assert-InstallRejected { & $damaged } 'Files differ from bundle.sha256.'
    Assert-InstallResult (-not (Test-Path -LiteralPath $userRoot)) 'Rejected source created a profile.'
    $null = & $old
    Assert-ActiveBuild $old $bundle
    Assert-InstallResult ((Get-InstallState $bundle) -ceq (Get-InstallState (Join-Path $box 'v3\PlotNib.bundle'))) 'Unexpected first-install contents.'
    $before = Get-InstallState $userRoot
    $null = & $old
    & $new -Update -WhatIf
    Assert-InstallRejected { & $new } 'use -Update'
    Assert-InstallRejected { & $damaged -Update } 'Files differ from bundle.sha256.'
    Assert-InstallResult ($before -ceq (Get-InstallState $userRoot)) 'An unapproved or invalid upgrade changed the profile.'

    # Exercise the normal path before injecting faults into a fresh installation.
    $null = & $new -Update
    Assert-ActiveBuild $new $bundle
    $direct = @(Get-ChildItem -LiteralPath $plugins -Directory -Filter 'PlotNib.backup-*')
    Assert-InstallResult ($direct.Count -eq 1) 'Direct upgrade backup missing.'
    Assert-ActiveBuild $old $direct[0].FullName
    Assert-InstallResult ((Get-FileHash -LiteralPath (Join-Path $direct[0].FullName 'previous.xml')).Hash -eq
        (Get-FileHash -LiteralPath (Join-Path $box 'v3\PlotNib.bundle\PackageContents.xml')).Hash) 'Wrong previous manifest.'
    Assert-InstallResult (@(Get-ChildItem -LiteralPath $plugins -Directory -Filter 'PlotNib.pending-*').Count -eq 0) 'Pending stage left after successful upgrade.'
    [IO.Directory]::Move($userRoot,(Join-Path $box 'ok'))
    $null = & $old
    Assert-InstallResult ($before -ceq (Get-InstallState $userRoot)) 'Fresh rollback fixture differs from the first installation.'

    # A conflicting, already present module must not be overwritten or activated.
    [void][IO.Directory]::CreateDirectory($newDir)
    [IO.File]::WriteAllText((Join-Path $newDir 'PlotNib.dll'),'pre-existing')
    [IO.File]::WriteAllText((Join-Path $newDir 'collaborate.html'),'pre-existing')
    $prior = Get-InstallState $bundle
    Assert-InstallRejected { & $new -Update } 'Staged module mismatch.'
    Assert-InstallResult ($prior -ceq (Get-InstallState $bundle)) 'The conflicting module was overwritten.'
    [IO.Directory]::Move($newDir,(Join-Path $box 'conflict'))

    # Hold a read-only handle, like an older process using the previous module.
    $open = [IO.File]::Open($oldDll,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    try {
        $backups = @(Get-ChildItem -LiteralPath $plugins -Directory -Filter 'PlotNib.backup-*').Name
        Assert-InstallRejected { & $fault -Update } 'Files differ from bundle.sha256.'
        Assert-ActiveBuild $old $bundle
        $restored = @(Get-ChildItem -LiteralPath $plugins -Directory -Filter 'PlotNib.backup-*' | Where-Object { $_.Name -notin $backups })
        Assert-InstallResult ($restored.Count -eq 1) 'The failed switch did not preserve a separate backup.'
        Assert-ActiveBuild $old $restored[0].FullName
        $pending = @(Get-ChildItem -LiteralPath $bundle -File -Filter 'manifest-*.tmp')
        Assert-InstallResult ($pending.Count -eq 1 -and [IO.File]::ReadAllText($pending[0].FullName).EndsWith('!fault!')) 'The switch did not reach rollback.'
        $backups = @(Get-ChildItem -LiteralPath $plugins -Directory -Filter 'PlotNib.backup-*').Name
        $null = & $new -Update
        Assert-ActiveBuild $new $bundle
        $created = @(Get-ChildItem -LiteralPath $plugins -Directory -Filter 'PlotNib.backup-*' | Where-Object { $_.Name -notin $backups })
        Assert-InstallResult ($created.Count -eq 1) 'Successful upgrade backup missing.'
        Assert-ActiveBuild $old $created[0].FullName
        Assert-InstallResult ((Get-InstallState (Split-Path -Parent $oldDll)) -ceq (Get-InstallState (Join-Path $box 'v3\PlotNib.bundle\Contents\v0.3.0'))) 'Previous files changed.'
    } finally { $open.Dispose() }
    $before = Get-InstallState $userRoot
    $null = & $new
    Assert-InstallRejected { & $old -Update } 'Refusing a downgrade.'
    Assert-InstallResult ($before -ceq (Get-InstallState $userRoot)) 'Reinstall or downgrade changed the profile.'
    [IO.File]::AppendAllText((Join-Path $newDir 'collaborate.html'),'modified')
    $before = Get-InstallState $userRoot
    Assert-InstallRejected { & $new -Update } 'Files differ from bundle.sha256.'
    Assert-InstallResult ($before -ceq (Get-InstallState $userRoot)) 'A modified installed package was overwritten.'
    # A non-PlotNib package in the same location must never be adopted.
    [IO.File]::WriteAllText((Join-Path $bundle 'PackageContents.xml'),'<ApplicationPackage Name="Other" AppVersion="0.3.0"/>')
    $before = Get-InstallState $userRoot
    Assert-InstallRejected { & $new -Update } 'Unexpected PlotNib manifest.'
    Assert-InstallResult ($before -ceq (Get-InstallState $userRoot)) 'An unrelated package changed.'

    # Exercise the real new manifest against both legacy and first branded installations.
    [IO.Directory]::Move($userRoot,(Join-Path $box 'prior'))
    $xml = ([xml][IO.File]::ReadAllText((Join-Path $repo 'PackageContents.xml'))).ApplicationPackage
    $version = $xml.AppVersion
    Assert-InstallResult ($version -match '^[0-9]+\.[0-9]+\.[0-9]+$' -and [version]$version -gt [version]'0.10.0') 'Expected a newer PlotNib release.'
    Assert-InstallResult ($xml.ProductCode -and $xml.ProductCode -ne '{0EE0532C-7F19-46DD-8FCC-E45737F0E8D2}') 'Reused product code from 0.10.0.'
    $branded = New-InstallerFixture 'PlotNib' $version -UseReleaseManifest
    foreach ($previousVersion in '0.9.0','0.10.0','0.10.1','0.11.0','0.12.0','0.13.1','0.14.0','0.15.0') {
        $legacy = New-InstallerFixture "plotnib-$previousVersion" $previousVersion
        $null = & $legacy
        $null = & $branded -Update
        Assert-ActiveBuild $branded $bundle
        $previous = @(Get-ChildItem -LiteralPath $plugins -Directory -Filter 'PlotNib.backup-*')
        Assert-InstallResult ($previous.Count -eq 1) 'Missing backup of the previously installed version.'
        Assert-ActiveBuild $legacy $previous[0].FullName
        Assert-InstallResult (@(Get-ChildItem -LiteralPath $plugins -Directory -Filter '*.bundle').Count -eq 1) 'Second installation created.'
        Assert-InstallRejected { & $legacy -Update } 'Refusing a downgrade.'
        [IO.Directory]::Move($userRoot,(Join-Path $box "prior-$previousVersion"))
    }
    Assert-InstallResult ([IO.File]::ReadAllText((Join-Path $repo 'install.ps1')) -ceq $original) 'Installer changed during the test.'
    Write-Output "PASS installer regression ($checks checks, PowerShell $($PSVersionTable.PSVersion))"
} finally {
    $resolved = (Get-Item -Force -LiteralPath $box)
    if ($resolved.Parent.FullName -eq $temp -and $resolved.FullName -eq $box -and
        $resolved.Name -match '^dt-ins-[0-9a-f]{12}$' -and -not ($resolved.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $resolved.FullName -Recurse -Force
    }
}
