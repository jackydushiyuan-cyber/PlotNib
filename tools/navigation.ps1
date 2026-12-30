# Run with Windows PowerShell 5.1. One request is bound to one running AutoCAD.
[CmdletBinding()]
param(
    [ValidateSet('state','open','layout','locate','go','back','clear','studio')]
    [string]$Action='state',
    [string]$Drawing, [string]$Layout, [string]$Handle, [string]$Text,
    [string]$Block, [string]$Query, [int]$ProcessId, [switch]$NoPanel
)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$request=$null
$result=$null
$lock=$null
$reason='connection'
try {
    if ($PSVersionTable.PSEdition -ne 'Desktop') {throw 'Run this script in Windows PowerShell 5.1 (powershell.exe).'}
    $all=@(Get-Process -Name acad -ErrorAction SilentlyContinue)
    if ($all.Count -ne 1 -or ($ProcessId -and $all[0].Id -ne $ProcessId)) {
        $reason='host_mismatch'
        throw 'Need exactly one AutoCAD desktop instance matching the requested process.'
    }
    $id=$all[0].Id
    # Process.MainWindowHandle may refer to a floating palette while it has
    # focus. Verify the actual COM window owner when those handles differ.
    function Test-PlotNibOwner([long]$WindowHandle) {
        if (!$WindowHandle) {return $false}
        $all[0].Refresh()
        if ($WindowHandle -eq $all[0].MainWindowHandle.ToInt64()) {return $true}
        if (!('PlotNib.WindowIdentity' -as [type])) {
            Add-Type -Namespace PlotNib -Name WindowIdentity -MemberDefinition @'
[System.Runtime.InteropServices.DllImport("user32.dll")]
public static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint owner);
'@
        }
        [uint32]$owner=0
        $thread=[PlotNib.WindowIdentity]::GetWindowThreadProcessId([IntPtr]$WindowHandle,[ref]$owner)
        return ($thread -ne 0 -and $owner -eq $id)
    }
    # During a palette or document transition AutoCAD briefly changes its
    # top-level window. Wait for a positive match, never target a different PID.
    $readyUntil=[DateTime]::UtcNow.AddSeconds(6)
    do {
        $connected=$false
        try {
            $acad=[Runtime.InteropServices.Marshal]::GetActiveObject('AutoCAD.Application.24')
            $connected=(Test-PlotNibOwner $acad.HWND) -and $null -ne $acad.GetAcadState()
        } catch { $connected=$false }
        if (!$connected) {Start-Sleep -Milliseconds 200}
    } while (!$connected -and [DateTime]::UtcNow -lt $readyUntil)
    if (!$connected) {throw 'Cannot identify the AutoCAD window. Wait for startup and check the desktop.'}
    $reason='busy'
    if (!$acad.GetAcadState().IsQuiescent -or !$acad.Documents.Count -or $null -eq $acad.ActiveDocument) {throw 'Wait for startup, open a drawing and finish the current CAD command.'}
    $doc=$acad.ActiveDocument
    $expected=if ($doc.Path) {$doc.FullName} else {$doc.Name}
    if ($Action -eq 'state') {
        # No commands on the read path. Preserve PICKFIRST even while inspecting it.
        $chosen=$doc.PickfirstSelectionSet
        $ids=@(for($i=0;$i -lt $chosen.Count;$i++){$chosen.Item($i).Handle})
        $tabs=@($doc.Layouts | Sort-Object TabOrder | ForEach-Object {$_.Name})
        $open=@($acad.Documents | ForEach-Object {if($_.Path){$_.FullName}else{$_.Name}})
        $center=$doc.GetVariable('VIEWCTR')
        $viewHeight=$doc.GetVariable('VIEWSIZE')
        $screen=$doc.GetVariable('SCREENSIZE')
        $view=@($center[0],$center[1],($viewHeight*$screen[0]/$screen[1]),$viewHeight)
        $tab=$doc.ActiveLayout.Name
        if ($acad.ActiveDocument.Name -ne $doc.Name -or $tab -ne $doc.ActiveLayout.Name) {throw 'Active document or layout changed while reading.'}
        [ordered]@{ok=$true;code='ok';pid=$id;action=$Action;file=$expected;layout=$tab;layouts=$tabs;documents=$open;selection=$ids;view=$view} | ConvertTo-Json -Depth 5 -Compress
        return
    }
    $reason='invalid_target'
    if ($Action -eq 'studio' -and ($Layout -or $Text -or $Block -or $Handle -or $Query -or ($Drawing -and $Drawing -ne $expected))) {
        throw 'Studio only opens the current drawing and layout. Use go first, then studio.'
    }
    if ($Action -in 'go','locate','open','layout' -and !$Drawing -and !($Action -eq 'go' -and $Query)) {
        throw 'Pass the exact DWG path returned by state, or an absolute local path for open/go.'
    }
    if ($Action -eq 'layout' -and !$Layout) {throw 'Specify a layout.'}
    if ($Action -eq 'clear' -and !$Drawing) {$Drawing=$expected}
    if ($Action -in 'clear','layout','locate','back' -and $Drawing -and $Drawing -ne $expected) {throw 'This action requires the current drawing.'}
    $reason='plugin_required'
    $manifest=Join-Path $env:APPDATA 'Autodesk\ApplicationPlugins\PlotNib.bundle\PackageContents.xml'
    $minimum=if ($Action -eq 'studio') {'0.17.0'} else {'0.16.0'}
    if (!(Test-Path -LiteralPath $manifest -PathType Leaf) -or [version]([xml][IO.File]::ReadAllText($manifest)).ApplicationPackage.AppVersion -lt [version]$minimum -or
        (Get-Item -LiteralPath $manifest).LastWriteTimeUtc -gt $all[0].StartTime.ToUniversalTime()) {
        throw "Install PlotNib $minimum or newer and restart AutoCAD before using navigation."
    }
    $folder=Join-Path $env:LOCALAPPDATA 'PlotNib'
    foreach ($part in @($folder,(Join-Path $folder 'Navigation'))) {
        $dir=[IO.Directory]::CreateDirectory($part)
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Navigation needs a local directory.'}
    }
    $reason='busy'
    $lock=[IO.File]::Open((Join-Path $part "$id.lock"),'OpenOrCreate','ReadWrite','None')
    $ticket=[guid]::NewGuid().ToString('N')
    $request=Join-Path $part "$ticket.request.json"
    $result=[IO.Path]::ChangeExtension($request,'result')
    $deadline=[datetime]::UtcNow.AddSeconds(25)
    $data=[ordered]@{action=$Action.ToLowerInvariant();file=$Drawing;layout=$Layout;query=$Query;handle=$Handle;text=$Text;block=$Block;
        pid=$id;expectedFile=$expected;expires=$deadline.Ticks;show=(!$NoPanel.IsPresent)}
    foreach ($key in @($data.Keys)) {if ($data[$key] -is [string] -and !$data[$key]) {$data.Remove($key)}}
    $bytes=[Text.Encoding]::UTF8.GetBytes(($data|ConvertTo-Json -Compress))
    if($bytes.Length -gt 16384){throw 'Request too large.'}
    $stream=[IO.File]::Open($request,'CreateNew','Write','None')
    try {$stream.Write($bytes,0,$bytes.Length)}finally{$stream.Dispose()}
    if (@(Get-Process -Name acad -ErrorAction SilentlyContinue).Count -ne 1 -or !(Test-PlotNibOwner $acad.HWND) -or
        !$acad.GetAcadState().IsQuiescent -or $doc.Name -ne $acad.ActiveDocument.Name) {throw 'Document or process changed.'}
    $doc.SendCommand("DWGNAVREQUEST "+$ticket+[char]13)
    $reason='timeout'
    while (![IO.File]::Exists($result) -and [datetime]::UtcNow -lt $deadline) {Start-Sleep -Milliseconds 120}
    if (![IO.File]::Exists($result)) {throw 'No response from PlotNib. Check the command line, then read state before retrying.'}
    $raw=[IO.File]::ReadAllText($result)
    $answer=$raw|ConvertFrom-Json
    if ($answer.pid -ne $id) {throw 'The reply came from a different instance.'}
    Write-Output $raw
    if (!$answer.ok) {exit 2}
} catch {
    [ordered]@{ok=$false;code=$reason;message=$_.Exception.Message}|ConvertTo-Json -Compress
    exit 1
} finally {
    foreach($item in @($request,$result)) {if ($item -and [IO.File]::Exists($item)) {[IO.File]::Delete($item)}}
    if ($lock) {$lock.Dispose()}
}
