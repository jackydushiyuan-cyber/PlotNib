#requires -Version 7
# A disposable test certificate for an inert fixture only. Never add a root or publisher.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$SignTool, [Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows -or [IO.Path]::GetFileName($SignTool) -ne 'signtool.exe') { throw 'Expected Windows SDK SignTool.' }
$root = [IO.Path]::GetFullPath($OutDir)
if (Test-Path -LiteralPath $root) { throw 'Choose a new probe directory.' }
[void][IO.Directory]::CreateDirectory($root)
$source = Join-Path $root 'Fixture.cs'
$file = Join-Path $root 'Fixture.dll'
[IO.File]::WriteAllText($source,'public class Probe { public const string Label = "TEST ONLY"; }')
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /platform:x64 /target:library "/out:$file" $source
if ($LASTEXITCODE) { throw 'Probe compilation failed.' }
Copy-Item -LiteralPath $file -Destination (Join-Path $root 'Before.dll')
$key = [Security.Cryptography.RSA]::Create(2048)
try {
    $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=PlotNib disposable fixture only', $key, [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $eku = [Security.Cryptography.OidCollection]::new()
    [void]$eku.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
    $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($eku,$true))
    $now = [DateTimeOffset]::UtcNow
    $cert = $request.CreateSelfSigned($now.AddMinutes(-2),$now.AddMinutes(15))
    try {
        $signature = Set-AuthenticodeSignature -LiteralPath $file -Certificate $cert -HashAlgorithm SHA256
        $observed = Get-AuthenticodeSignature -LiteralPath $file
        if (-not $observed.SignerCertificate -or $observed.SignerCertificate.Thumbprint -ne $cert.Thumbprint -or
            $observed.Status -in 'Valid','NotSigned','HashMismatch') { throw "Expected untrusted self-signature. $($signature.Status) $($signature.StatusMessage)" }
    } finally { $cert.Dispose() }
} finally { $key.Dispose() }
& $SignTool verify /pa /all /q $file 2>&1 | Out-Null
if ($LASTEXITCODE -eq 0) { throw 'Untrusted test signature accepted.' }
Write-Output 'PASS ephemeral signing, isolated fixture, untrusted publisher rejected'
