[CmdletBinding()]
param(
    [switch]$InternalPreview,
    [string]$CertificateThumbprint,
    [string]$Publisher,
    [string]$EulaPath,
    [string]$SignToolPath,
    [string]$InnoSetupPath,
    [string]$TimestampUrl = 'https://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
if ($InternalPreview) { & (Join-Path $PSScriptRoot 'Publish-SingleExe.ps1') -InternalPreview; return }
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
Set-Location -LiteralPath $taskRoot
function Run-Checked([scriptblock]$Action) { & $Action; if ($LASTEXITCODE -ne 0) { throw "Release command failed with exit code $LASTEXITCODE" } }
if (-not $InternalPreview) {
    throw 'Customer publication of 2.1 is blocked pending multi-provider/CDC implementation and qualification. Use Publish-SingleExe.ps1 -InternalPreview for the one-EXE preview.'
    if (-not $CertificateThumbprint -or -not $Publisher -or -not $EulaPath) { throw 'Customer releases require an explicitly selected publisher code-signing certificate, publisher name, and approved EULA file.' }
    if (-not (Test-Path -LiteralPath $EulaPath)) { throw 'The approved EULA file does not exist.' }
    if (-not $env:SQLDIFF_TEST_SERVER) { throw 'Customer releases require SQLDIFF_TEST_SERVER and passing live database integration tests.' }
    if (-not (Test-Path -LiteralPath $SignToolPath) -or -not (Test-Path -LiteralPath $InnoSetupPath)) { throw 'Provide installed vendor SignTool and Inno Setup compiler paths.' }
    $taskCertificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
    if (-not $taskCertificate.HasPrivateKey -or $taskCertificate.NotAfter -le (Get-Date) -or $taskCertificate.EnhancedKeyUsageList.ObjectId.Value -notcontains '1.3.6.1.5.5.7.3.3') { throw 'The selected certificate is not valid for code signing.' }
}
$env:NODE_TLS_REJECT_UNAUTHORIZED = '1'
$taskOutput = Join-Path $taskRoot ('artifacts\release-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
if (Test-Path -LiteralPath $taskOutput) { throw 'Release output already exists.' }
New-Item -ItemType Directory -Path $taskOutput | Out-Null
Push-Location SQLDiff.Client
try {
    Run-Checked { npm ci --ignore-scripts }
    Run-Checked { npm audit --audit-level=low }
    Run-Checked { npm run build }
    Run-Checked { node ..\scripts\test-reports.mjs }
} finally { Pop-Location }
Run-Checked { dotnet restore SQLDiff.slnx --locked-mode }
Run-Checked { dotnet list SQLDiff.slnx package --vulnerable --include-transitive --format json --output-version 1 | Out-File -LiteralPath (Join-Path $taskOutput 'nuget-audit.json') -Encoding utf8 }
$taskAudit = Get-Content -LiteralPath (Join-Path $taskOutput 'nuget-audit.json') -Raw | ConvertFrom-Json
$taskVulnerable = @($taskAudit.projects | ForEach-Object { $_.frameworks } | ForEach-Object { @($_.topLevelPackages) + @($_.transitivePackages) } | Where-Object { $_.vulnerabilities })
if ($taskVulnerable.Count) { throw 'NuGet vulnerability audit failed.' }
Run-Checked { dotnet test SQLDiff.Tests\SQLDiff.Tests.csproj -c Release --no-restore --logger 'trx;LogFileName=release-tests.trx' --results-directory (Join-Path $taskOutput 'tests') }
if (-not $InternalPreview) {
    [xml]$taskTests = Get-Content -LiteralPath (Join-Path $taskOutput 'tests\release-tests.trx')
    $taskCounters = $taskTests.TestRun.ResultSummary.Counters
    if ([int]$taskCounters.notExecuted -gt 0) { throw 'Customer release cannot contain skipped integration tests.' }
}
Run-Checked { dotnet publish SQLDiff.Desktop\SQLDiff.Desktop.csproj -c Release -r win-x64 --self-contained true --no-restore -o (Join-Path $taskOutput 'desktop') }
Run-Checked { dotnet publish SQLDiff.Cli\SQLDiff.Cli.csproj -c Release -r win-x64 --self-contained true --no-restore -o (Join-Path $taskOutput 'cli') }
Copy-Item -LiteralPath README.md,SECURITY.md,THIRD-PARTY-NOTICES.md -Destination $taskOutput
Copy-Item -LiteralPath docs -Destination $taskOutput -Recurse
Run-Checked { python scripts\component-inventory.py --output (Join-Path $taskOutput 'component-inventory.json') --licenses (Join-Path $taskOutput 'third-party-licenses') }
Copy-Item -LiteralPath README.md,SECURITY.md,THIRD-PARTY-NOTICES.md -Destination (Join-Path $taskOutput 'desktop')
Copy-Item -LiteralPath (Join-Path $taskOutput 'third-party-licenses') -Destination (Join-Path $taskOutput 'desktop') -Recurse
Copy-Item -LiteralPath docs -Destination (Join-Path $taskOutput 'desktop') -Recurse
if (-not $InternalPreview) {
    Copy-Item -LiteralPath $EulaPath -Destination (Join-Path $taskOutput 'desktop\EULA.txt')
    foreach ($taskFile in @('desktop\SQLDiff.Desktop.exe','desktop\SQLDiff.Desktop.dll','desktop\SQLDiff.Api.dll','cli\SQLDiff.Cli.exe','cli\SQLDiff.Cli.dll','cli\SQLDiff.Api.dll')) {
        $taskPath = Join-Path $taskOutput $taskFile
        Run-Checked { & $SignToolPath sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $taskPath }
        if ((Get-AuthenticodeSignature -LiteralPath $taskPath).Status -ne 'Valid') { throw "Signature verification failed: $taskFile" }
    }
    Run-Checked { & $InnoSetupPath "/DPublishRoot=$(Join-Path $taskOutput 'desktop')" "/DReleaseOutput=$taskOutput" "/DPublisherName=$Publisher" "/DEulaFile=$([IO.Path]::GetFullPath($EulaPath))" setup.iss }
    $taskInstaller = Join-Path $taskOutput 'SQLDiff-Desktop-2.0.0-Setup.exe'
    Run-Checked { & $SignToolPath sign /sha1 $CertificateThumbprint /fd SHA256 /tr $TimestampUrl /td SHA256 $taskInstaller }
    if ((Get-AuthenticodeSignature -LiteralPath $taskInstaller).Status -ne 'Valid') { throw 'Installer signature verification failed.' }
}
$taskLabel = if ($InternalPreview) { 'INTERNAL-PREVIEW-UNSIGNED' } else { 'SIGNED-CUSTOMER-RELEASE' }
$taskManifest = [ordered]@{ version='2.0.0-rc.1'; channel=$taskLabel; generatedUtc=[DateTime]::UtcNow.ToString('o'); liveIntegrationTests=[bool]$env:SQLDIFF_TEST_SERVER; publisher=$Publisher }
$taskManifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskOutput 'release-manifest.json') -Encoding utf8
$taskZip = Join-Path $taskRoot ("artifacts\SQLDiff-2.0.0-rc.1-$taskLabel.zip")
if (Test-Path -LiteralPath $taskZip) { throw 'Release archive already exists. Preserve it and choose a new release version.' }
Compress-Archive -LiteralPath $taskOutput -DestinationPath $taskZip
Get-FileHash -LiteralPath $taskZip -Algorithm SHA256 | Format-List | Out-File -LiteralPath ($taskZip + '.sha256.txt') -Encoding utf8
Write-Output "Verified release artifacts: $taskOutput"
