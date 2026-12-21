[CmdletBinding()]
param([switch]$InternalPreview)
$ErrorActionPreference = 'Stop'
if (!$InternalPreview) { throw 'Customer publication is blocked: multi-provider live qualification, CDC/TLS implementation, 100-GB/fault qualification, signing and legal/support gates remain incomplete. Use -InternalPreview explicitly for an internal build.' }
$taskRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$taskDesktop = Join-Path $taskRoot 'SQLDiff.Desktop'
$taskStamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$taskEvidence = Join-Path $taskDesktop ('verification\' + $taskStamp)
$taskOutput = Join-Path $taskDesktop ('publish-multiprovider-' + $taskStamp)
if ((Test-Path -LiteralPath $taskOutput) -or (Test-Path -LiteralPath $taskEvidence)) { throw 'Publication output already exists.' }
New-Item -ItemType Directory -Path $taskOutput,$taskEvidence | Out-Null
function Invoke-Checked([scriptblock]$Action) { & $Action; if ($LASTEXITCODE -ne 0) { throw "Verification command failed: $LASTEXITCODE" } }
Push-Location $taskRoot
try {
    Invoke-Checked { dotnet restore SQLDiff.slnx --locked-mode }
    Invoke-Checked { node scripts\test-diagram.mjs }
    $env:NODE_TLS_REJECT_UNAUTHORIZED = '1'
    $env:NODE_USE_SYSTEM_CA = '1'
    Push-Location SQLDiff.Client
    try { Invoke-Checked { npm audit --audit-level=low } } finally { Pop-Location }
    $taskAuditFile = Join-Path $taskEvidence 'nuget-audit.json'
    Invoke-Checked { dotnet list SQLDiff.slnx package --vulnerable --include-transitive --format json --output-version 1 | Out-File -LiteralPath $taskAuditFile -Encoding utf8 }
    $taskAudit = Get-Content -LiteralPath $taskAuditFile -Raw | ConvertFrom-Json
    $taskVulnerable = @($taskAudit.projects | ForEach-Object { $_.frameworks } | ForEach-Object { @($_.topLevelPackages) + @($_.transitivePackages) } | Where-Object { $_.vulnerabilities })
    if ($taskVulnerable.Count) { throw 'Dependency vulnerability audit failed.' }
    Invoke-Checked { dotnet test SQLDiff.Tests\SQLDiff.Tests.csproj -c Release --no-restore --logger 'trx;LogFileName=tests.trx' --results-directory $taskEvidence }
    Invoke-Checked { dotnet publish SQLDiff.Desktop\SQLDiff.Desktop.csproj -p:PublishProfile=SingleFile -p:PublishDir="$taskOutput\" }
    $taskFiles = @(Get-ChildItem -LiteralPath $taskOutput -File)
    if ($taskFiles.Count -ne 1 -or $taskFiles[0].Name -ne 'SQLDiff.Desktop.exe' -or @(Get-ChildItem -LiteralPath $taskOutput -Directory).Count) { throw 'The distribution must contain exactly one EXE.' }
    $taskReport = Join-Path $taskEvidence 'bundle-self-test.json'
    $taskProcess = Start-Process -FilePath $taskFiles[0].FullName -ArgumentList @('--self-test','--report',('"' + $taskReport + '"')) -WindowStyle Hidden -PassThru
    if (!$taskProcess.WaitForExit(60000)) { throw 'Bundle self-test did not finish within the qualification timeout; inspect the owned test process.' }
    if ($taskProcess.ExitCode -ne 0 -or !(Test-Path -LiteralPath $taskReport)) { throw 'Bundle self-test failed.' }
    $taskChecks = Get-Content -LiteralPath $taskReport -Raw | ConvertFrom-Json
    if (!$taskChecks.passed) { throw 'Bundle report did not pass.' }
    Get-FileHash -LiteralPath $taskFiles[0].FullName -Algorithm SHA256 | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $taskEvidence 'sha256.json')
    Write-Output "Unsigned INTERNAL PREVIEW: $($taskFiles[0].FullName)"
    Write-Output "Verification evidence: $taskEvidence"
} finally { Pop-Location }
