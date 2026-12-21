# Installs/removes the transparent per-user OMNIX Office registration maintenance task.
# The task runs at interactive user logon with LIMITED privileges and exits immediately after
# scanning/repairing OMNIX-owned registration for supported installed Office hosts.
#
# Ownership: the task is removed only when its action points at THIS
# installation's scanner, so uninstalling an older OMNIX copy never breaks
# a newer installation's maintenance. After registering, the task is read
# back and verified (action bound to the installed scanner, Limited run
# level, current-user logon trigger) instead of trusting that registration
# alone produced the intended task.

[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$InstallDir,
    [switch]$Remove,
    [string]$ReportPath = "$env:LOCALAPPDATA\OMNIX\logs\office-maintenance-task.json"
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$taskName = 'OMNIX Office Registration Maintenance'
$scriptPath = Join-Path $InstallDir 'office-registration-maintenance.ps1'
$report = [ordered]@{
    TestId = 'OFFICE-MAINTENANCE-TASK-001'
    EvidenceSchema = 3
    TimestampUtc = [DateTime]::UtcNow.ToString('o')
    TaskName = $taskName
    RequestedAction = if ($Remove) { 'Remove' } else { 'InstallOrRepair' }
    Registered = $false
    OwnedByThisInstall = $false
    ActionBoundToInstalledScanner = $false
    RunLevel = 'Limited'
    Trigger = 'AtLogOnCurrentUser'
    ExecutionPolicyOverride = $false
    ExecutionPolicyProcessOnly = 'RemoteSigned'
    Pass = $false
    Error = $null
}

function Test-TaskBoundToThisInstall($Task) {
    if ($null -eq $Task) { return $false }
    $actionText = (@($Task.Actions | ForEach-Object {
        ([string]$_.Execute) + ' ' + ([string]$_.Arguments)
    }) -join ' ')
    return ($actionText.IndexOf($scriptPath, [StringComparison]::OrdinalIgnoreCase) -ge 0)
}

try {
    Import-Module ScheduledTasks -ErrorAction Stop

    if ($Remove) {
        $existing = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        $report.Registered = ($null -ne $existing)
        $report.OwnedByThisInstall = Test-TaskBoundToThisInstall $existing
        $report.ActionBoundToInstalledScanner = $report.OwnedByThisInstall
        if ($null -ne $existing -and $report.OwnedByThisInstall) {
            Unregister-ScheduledTask -TaskName $taskName -Confirm:$false -ErrorAction Stop
            $report.Registered = ($null -ne (Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue))
            $report.Pass = (-not $report.Registered)
        }
        elseif ($null -ne $existing) {
            # Another OMNIX installation owns the task; keeping it is the
            # correct outcome for this uninstall, not a failure.
            $report.Error = 'Maintenance task belongs to another OMNIX installation and was kept.'
            $report.Pass = $true
        }
        else {
            $report.Pass = $true
        }
    }
    else {
        if (-not (Test-Path -LiteralPath $scriptPath -PathType Leaf)) {
            throw "Maintenance script missing: $scriptPath"
        }

        $exe = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"
        # Process-only RemoteSigned, exactly like the installer's own helper
        # launcher: without it the task (and the Start Menu rescan shortcut)
        # is dead on a default Windows client, whose execution policy is
        # Restricted. This changes no persistent policy, and a Group Policy
        # execution-policy setting still takes precedence over it.
        $taskArgs = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "' +
                $scriptPath + '" -InstallDir "' + $InstallDir + '" -Quiet'
        $action = New-ScheduledTaskAction -Execute $exe -Argument $taskArgs

        $currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
        $principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
            -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 5)

        Register-ScheduledTask -TaskName $taskName -Action $action -Trigger $trigger -Principal $principal `
            -Settings $settings -Description 'OMNIX checks supported Excel/Word/PowerPoint registration for the current user after sign-in. No elevation, Trust Center or Office Resiliency changes; process-only RemoteSigned execution policy (Group Policy still wins).' -Force | Out-Null

        $created = Get-ScheduledTask -TaskName $taskName -ErrorAction Stop
        $report.Registered = ($null -ne $created)
        $report.OwnedByThisInstall = Test-TaskBoundToThisInstall $created
        $report.ActionBoundToInstalledScanner = $report.OwnedByThisInstall
        $limited = ([string]$created.Principal.RunLevel -ne 'Highest')
        $currentUserScoped = [string]::Equals(
            [string]$created.Principal.UserId, $currentUser, [StringComparison]::OrdinalIgnoreCase)
        $logonTrigger = (@($created.Triggers | Where-Object {
            $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger'
        }).Count -gt 0)
        $report.Pass = [bool]($report.Registered -and $report.ActionBoundToInstalledScanner -and
            $limited -and $currentUserScoped -and $logonTrigger)
        if (-not $report.Pass) {
            $report.Error = "Maintenance task read-back verification failed: bound=$($report.ActionBoundToInstalledScanner) limited=$limited currentUser=$currentUserScoped logonTrigger=$logonTrigger."
        }
    }
}
catch {
    $report.Error = $_.Exception.Message
    $report.Pass = $false
}

try {
    $dir = Split-Path -Parent $ReportPath
    if ($dir) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $ReportPath -Encoding UTF8
} catch { }

$report | ConvertTo-Json -Depth 6
if (-not $report.Pass) { exit 1 }
exit 0
