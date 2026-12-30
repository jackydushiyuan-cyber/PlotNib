#requires -Version 5.1
param([switch]$Render)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$src=Join-Path $root 'src'
$tmp=Join-Path ([IO.Path]::GetTempPath()) ('dt-dialog-'+[Guid]::NewGuid().ToString('N').Substring(0,10))
[void](New-Item -ItemType Directory -Path $tmp)
function Get-DwgDialogPart([string]$Code,[string]$Start,[string]$End){
    $i=if ($Start) {$Code.IndexOf($Start,[StringComparison]::Ordinal)} else {0}
    $j=if ($End) {$Code.IndexOf($End,[StringComparison]::Ordinal)} else {$Code.Length}
    if ($i -lt 0 -or $j -le $i -or ($Start -and $i -ne $Code.LastIndexOf($Start,[StringComparison]::Ordinal)) -or
            ($End -and $j -ne $Code.LastIndexOf($End,[StringComparison]::Ordinal))) {
        throw "Update the dialog test boundaries: $Start / $End"
    }
    return $Code.Substring($i,$j-$i)
}
function Write-DwgDialogUnit([string]$Code,[string]$Name){
    if (-not $Code.Contains('using Forms=System.Windows.Forms;')) {throw 'Unexpected dialog alias.'}
    $copy=$Code.Replace('using Forms=System.Windows.Forms;','using Forms=PlotNib.DialogPort;').Replace('Process.Start(','DialogPort.Launch(')
    if ($copy -match 'System.Windows.Forms|Process\.Start|Directory\.Move|OfficeDraft\.Create|ReadDwgFile') {
        throw 'Unsubstituted external effect in the test projection.'
    }
    $file=Join-Path $tmp $Name
    [IO.File]::WriteAllText($file,$copy)
    return $file
}
# Keep OfficeStart, OfficePrompt, OfficeInput, ChooseSeats, LibraryGuard and OfficeLibrary.
# Substitute only the native file/folder pickers, process launch, page I/O and CAD work.
$cmd=[IO.File]::ReadAllText((Join-Path $src 'OfficeCommands.cs'))
$catalog=[IO.File]::ReadAllText((Join-Path $src 'OfficeCatalogue.cs'))
$entry=(Get-DwgDialogPart $cmd '' 'static string[] Furnish(')+
    (Get-DwgDialogPart $cmd 'static string OfficePickBrief(' 'static string OfficePage(')+
    (Get-DwgDialogPart $cmd 'static string OfficePrompt(' '')
$pick=(Get-DwgDialogPart $catalog '' 'static DrawingContext LibraryRead(')+
    (Get-DwgDialogPart $catalog '[CommandMethod("DWGLIBRARY"' '')
$files=@((Write-DwgDialogUnit $entry 'Entry.cs'),(Write-DwgDialogUnit $pick 'Catalogue.cs'))
foreach($f in 'History','Changes','Journal','Ledger','Project','ProjectRestore','Worktrees','ObjectLinks','InheritedLinks',
        'DialogLayout','OfficeBrief','FurnitureSelection','Proposal'){
    $files+=Join-Path $src "$f.cs"
}
$files+=@(Get-ChildItem -LiteralPath $src -File -Filter 'ProjectUI*.cs' | ForEach-Object {$_.FullName})
$files+=Join-Path $PSScriptRoot 'OfficeDialogTests.cs'
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$exe=Join-Path $tmp 'OfficeDialogTests.exe'
& $compiler /nologo /langversion:5 /codepage:65001 /utf8output /optimize+ /platform:x64 /target:exe "/out:$exe" /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Runtime.Serialization.dll /reference:System.Xml.Linq.dll @files
if($LASTEXITCODE -ne 0){throw 'Dialog tests did not compile.'}
$flags=@()
if($Render){$flags+='--render'}
& $exe @flags
if($LASTEXITCODE -ne 0){throw 'Office dialogs failed.'}
