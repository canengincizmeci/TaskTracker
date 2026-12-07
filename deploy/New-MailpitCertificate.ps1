#Requires -Version 7.4
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$directory = Join-Path $PSScriptRoot '../artifacts/mailpit-tls'
$certificatePath = Join-Path $directory 'cert.pem'
$keyPath = Join-Path $directory 'key.pem'
if ((Test-Path -LiteralPath $certificatePath) -or (Test-Path -LiteralPath $keyPath)) {
    throw 'A Mailpit certificate or key already exists. Reuse it or move both files before rotating.'
}

$key = [System.Security.Cryptography.RSA]::Create(2048)
try {
    $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
        'CN=TaskTracker Local Mailpit', $key,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256,
        [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $names = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
    $names.AddIpAddress([System.Net.IPAddress]::Loopback)
    $names.AddDnsName('localhost')
    $names.AddDnsName('mailpit')
    $request.CertificateExtensions.Add($names.Build())
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($false, $false, 0, $true))
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new('DigitalSignature, KeyEncipherment', $true))
    $serverAuthentication = [System.Security.Cryptography.OidCollection]::new()
    [void]$serverAuthentication.Add([System.Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.1'))
    $request.CertificateExtensions.Add(
        [System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($serverAuthentication, $true))

    $now = [DateTimeOffset]::UtcNow
    $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddDays(30))
    try {
        [void][System.IO.Directory]::CreateDirectory($directory)
        New-Item -ItemType File -Path $certificatePath -Value ($certificate.ExportCertificatePem()) | Out-Null
        New-Item -ItemType File -Path $keyPath -Value ($key.ExportPkcs8PrivateKeyPem()) | Out-Null
        Write-Output "Certificate thumbprint $($certificate.Thumbprint)"
    }
    finally { $certificate.Dispose() }
}
finally { $key.Dispose() }
