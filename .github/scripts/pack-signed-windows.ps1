$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $env:WINDOWS_CERT_BASE64 -or -not $env:WINDOWS_CERT_PASSWORD) {
    throw 'Windows signing is enabled but credentials are missing.'
}
$version = $env:RELEASE_VERSION.TrimStart('v')
$certFile = Join-Path $env:RUNNER_TEMP 'music-sorter-signing.pfx'
$tool = Join-Path $env:RUNNER_TEMP 'velopack-tool'
$packages = Join-Path $env:RUNNER_TEMP 'velopack-windows'
$release = 'artifacts/update'
$certificate = $null
try {
    [IO.File]::WriteAllBytes($certFile, [Convert]::FromBase64String($env:WINDOWS_CERT_BASE64))
    $password = ConvertTo-SecureString $env:WINDOWS_CERT_PASSWORD -AsPlainText -Force
    $certificate = @(Import-PfxCertificate -FilePath $certFile -CertStoreLocation Cert:\CurrentUser\My -Password $password) |
        Where-Object { $_.HasPrivateKey } | Select-Object -First 1
    if (-not $certificate) { throw 'No code-signing private key was imported.' }
    dotnet tool install vpk --tool-path $tool --version 1.2.161
    & (Join-Path $tool 'vpk.exe') pack --packId MusicSorter.Windows --packTitle MusicSorter --packVersion $version --packDir artifacts/publish --mainExe MusicSorter.exe --channel win --outputDir $packages --signParams "/sha1 $($certificate.Thumbprint) /fd sha256 /td sha256 /tr http://timestamp.digicert.com"
    $installer = @(Get-ChildItem $packages -Filter '*Setup.exe')
    if ($installer.Count -ne 1 -or (Get-AuthenticodeSignature $installer[0].FullName).Status -ne 'Valid') {
        throw 'A trusted, signed Windows installer was not produced.'
    }
    New-Item -ItemType Directory -Force $release | Out-Null
    Copy-Item $installer[0].FullName "$release/music-sorter-windows-x64-setup.exe"
    Copy-Item "$packages/MusicSorter.Windows-$version-full.nupkg" "$release/"
    Copy-Item "$packages/releases.win.json" "$release/"
} finally {
    if ($certificate) { Remove-Item "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -Force }
    if (Test-Path $certFile) { Remove-Item $certFile -Force }
}
