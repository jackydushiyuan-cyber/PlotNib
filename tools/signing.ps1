# Validate only the three first-party Windows files. No certificate import or network upload.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Directory,
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$SignerSha256,
    [string]$SignTool
)
$ErrorActionPreference = 'Stop'
if ($SignerSha256 -and ($SignerSha256 -notmatch '^[a-fA-F0-9]{64}$' -or
    [IO.Path]::GetFileName($SignTool) -ne 'signtool.exe' -or -not (Test-Path -LiteralPath $SignTool -PathType Leaf))) {
    throw 'Provide the approved signer certificate SHA-256 and Windows SDK SignTool.'
}
$expected = @('PlotNib.dll','PlotNib.exe','PlotNibAssistant.exe')
$entries = @(Get-ChildItem -LiteralPath $Directory -Force)
if ($entries.Count -ne 3 -or (Compare-Object @($entries.Name) $expected -CaseSensitive)) { throw 'Unexpected binary set.' }
foreach ($item in $entries) {
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Expected a regular file.' }
    $file = $item.FullName
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($file)
    if ($info.ProductName -cne 'PlotNib' -or $info.ProductVersion -cne "$Version.0" -or $info.FileVersion -cne "$Version.0") {
        throw "Product/version mismatch in $($item.Name)."
    }
    $auth = Get-AuthenticodeSignature -LiteralPath $file
    if ($SignerSha256) {
        if ($auth.Status -ne 'Valid' -or $auth.SignatureType -ne 'Authenticode' -or
            -not $auth.SignerCertificate -or -not $auth.TimeStamperCertificate) {
            throw "Missing trusted timestamped Authenticode signature in $($item.Name)."
        }
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $pin = [BitConverter]::ToString($sha.ComputeHash($auth.SignerCertificate.RawData)).Replace('-','') }
        finally { $sha.Dispose() }
        if ($pin -ne $SignerSha256) { throw 'Unexpected signing certificate.' }
        & $SignTool verify /pa /all /tw /q $file
        if ($LASTEXITCODE -ne 0) { throw 'SignTool reported a failure or a warning.' }
    } elseif ($auth.Status -ne 'NotSigned') {
        throw 'Unexpected signature in the unsigned input.'
    }
    Write-Output "CHECKED $($item.Name) $($auth.Status) $($info.ProductVersion)"
}
Write-Output 'PASS file identities'
