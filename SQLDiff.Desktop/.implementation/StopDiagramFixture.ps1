$ErrorActionPreference = 'Stop'
$taskListeners = @(Get-NetTCPConnection -LocalAddress '127.0.0.1' -LocalPort 54339 -State Listen -ErrorAction SilentlyContinue)
if (!$taskListeners.Count) { Write-Output 'Diagram fixture already stopped.'; exit 0 }
foreach ($taskFixtureId in @($taskListeners.OwningProcess | Select-Object -Unique)) {
    $taskProcess = Get-CimInstance Win32_Process -Filter "ProcessId=$taskFixtureId"
    if ($taskProcess.Name -ne 'node.exe' -or $taskProcess.CommandLine -notmatch '(?i)(?:^|\s|")\.implementation[\\/]diagram-ui-server\.mjs"?\s*$') { throw 'Listener ownership did not match the diagram test fixture; no process was stopped.' }
    Stop-Process -Id $taskFixtureId
    Write-Output 'Stopped the temporary diagram UI fixture.'
}
