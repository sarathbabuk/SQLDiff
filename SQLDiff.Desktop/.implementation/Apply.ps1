$ErrorActionPreference = 'Stop'
$taskRoot = 'C:\Users\KoSa598\OneDrive - HP Inc\Projects\MyProjects\SQLDiff'
$taskStage = Join-Path $PSScriptRoot 'stage'
$taskBackup = Join-Path $PSScriptRoot 'backup'
$taskManifestPath = Join-Path $PSScriptRoot 'applied.json'
$taskManifest = @{}
if (Test-Path -LiteralPath $taskManifestPath) { $taskOldManifest = Get-Content -LiteralPath $taskManifestPath -Raw | ConvertFrom-Json; foreach ($taskProperty in $taskOldManifest.PSObject.Properties) { $taskManifest[$taskProperty.Name] = $taskProperty.Value } }
$taskChanges = 0
foreach ($taskFile in Get-ChildItem -LiteralPath $taskStage -File -Recurse) {
    $taskRelative = $taskFile.FullName.Substring($taskStage.Length + 1)
    $taskTarget = [IO.Path]::GetFullPath((Join-Path $taskRoot $taskRelative))
    if (!$taskTarget.StartsWith($taskRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Target escapes project root.' }
    $taskHash = (Get-FileHash -LiteralPath $taskFile.FullName -Algorithm SHA256).Hash
    if (Test-Path -LiteralPath $taskTarget) {
        $taskCurrent = (Get-FileHash -LiteralPath $taskTarget -Algorithm SHA256).Hash
        if ($taskHash -eq $taskCurrent) { continue }
        if ($taskManifest.ContainsKey($taskRelative) -and $taskManifest[$taskRelative] -ne $taskCurrent) { throw "Concurrent edit detected: $taskRelative" }
        $taskBackupFile = Join-Path $taskBackup $taskRelative
        if (!(Test-Path -LiteralPath $taskBackupFile)) { New-Item -ItemType Directory -Path (Split-Path $taskBackupFile) -Force | Out-Null; Copy-Item -LiteralPath $taskTarget -Destination $taskBackupFile }
    }
    New-Item -ItemType Directory -Path (Split-Path $taskTarget) -Force | Out-Null
    Copy-Item -LiteralPath $taskFile.FullName -Destination $taskTarget -Force
    $taskManifest[$taskRelative] = $taskHash
    $taskChanges++
}
$taskManifest | ConvertTo-Json | Set-Content -LiteralPath $taskManifestPath
Write-Output "Applied $taskChanges staged source files; originals preserved in .implementation/backup."
