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
    # Default resolved at report-write time, not here: with LOCALAPPDATA
    # unset the param-default form becomes the root-relative
    # "\OMNIX\logs\..." and the report would be created at the drive root.
    [string]$ReportPath = ''
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Resolve-InstallDir([string]$Dir) {
    # The resolved path is PERSISTED in the scheduled-task action and
    # replayed at logon from an unrelated current directory, so a
    # relative/quoted/%VAR% InstallDir must be absolutized here or the
    # logon scan points at a folder that does not exist there. An
    # undefined %VAR% (left literal by ExpandEnvironmentVariables) and
    # an empty value fail closed instead of registering a dead task.
    $trimmed = if ($null -eq $Dir) { '' } else { $Dir.Trim().Trim('"').Trim() }
    if ([string]::IsNullOrWhiteSpace($trimmed)) {
        throw 'InstallDir is empty; pass the OMNIX installation directory.'
    }
    $expanded = [Environment]::ExpandEnvironmentVariables($trimmed)
    if ($expanded -match '(^|[\\/])%[^%\\/]+%') {
        throw "InstallDir contains an undefined environment variable: $trimmed"
    }
    [IO.Path]::GetFullPath($expanded)
}

$taskName = 'OMNIX Office Registration Maintenance'
$script:installDirError = $null
try { $InstallDir = Resolve-InstallDir $InstallDir } catch {
    # Report through the normal JSON/exit-1 path below, not a bare throw.
    $script:installDirError = $_.Exception.Message
}
$scriptPath = if ([string]::IsNullOrWhiteSpace($InstallDir)) { '' } else {
    Join-Path $InstallDir 'office-registration-maintenance.ps1'
}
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

function Get-TaskActionText($Task) {
    if ($null -eq $Task) { return '' }
    return (@($Task.Actions | ForEach-Object {
        ([string]$_.Execute) + ' ' + ([string]$_.Arguments)
    }) -join ' ')
}

function Test-TaskBoundToThisInstall($Task) {
    if ($null -eq $Task) { return $false }
    # Exact token, not substring: "...\office-registration-maintenance.ps1.evil"
    # or a longer sibling path containing ours as a prefix is NOT this
    # installation's task, and must never be removed/claimed as owned.
    $pattern = '(?i)(^|[\s"])' + [regex]::Escape($scriptPath) + '($|[\s"])'
    return ((Get-TaskActionText $Task) -match $pattern)
}

function Get-TaskScannerPath($Task) {
    $m = [regex]::Match((Get-TaskActionText $Task), '(?i)-File\s+"([^"]+)"')
    if ($m.Success) { return $m.Groups[1].Value }
    $m = [regex]::Match((Get-TaskActionText $Task), '(?i)-File\s+(\S+)')
    if ($m.Success) { return $m.Groups[1].Value }
    return $null
}

try {
    if ($script:installDirError) { throw $script:installDirError }
    Import-Module ScheduledTasks -ErrorAction Stop

    if ($Remove) {
        $existing = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        $report.Registered = ($null -ne $existing)
        $report.OwnedByThisInstall = Test-TaskBoundToThisInstall $existing
        $report.ActionBoundToInstalledScanner = $report.OwnedByThisInstall
        if ($null -ne $existing -and $report.OwnedByThisInstall) {
            # Stop a running instance first: unregistering alone lets it
            # finish and re-write registration + logs after the uninstall
            # sweep, resurrecting residue. Best-effort: not running is fine.
            try { Stop-ScheduledTask -TaskName $taskName -ErrorAction Stop } catch { }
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

        # Ownership on install too, not only on remove: Register -Force
        # used to steal the single named task from another OMNIX
        # installation, whose logon repair then silently stopped (and
        # uninstalling this copy removed the task entirely). A task
        # bound to another installation whose scanner still exists is
        # left alone and reported as failure; a stale task pointing at
        # a deleted scanner is taken over.
        $existingTask = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
        if ($null -ne $existingTask -and -not (Test-TaskBoundToThisInstall $existingTask)) {
            $otherScanner = Get-TaskScannerPath $existingTask
            if ($otherScanner -and (Test-Path -LiteralPath $otherScanner -PathType Leaf)) {
                $report.Registered = $true
                throw "Maintenance task belongs to another OMNIX installation ($otherScanner) and was kept; this installation has no logon re-scan task."
            }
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
        # Read-back may be bare username while identity is
        # DOMAIN\user (or SID): compare bare names too, else a
        # correctly-scoped task reports currentUser=False.
        $taskUser = [string]$created.Principal.UserId
        $bareTask = ($taskUser -split '\\')[-1]
        $bareCurrent = ($currentUser -split '\\')[-1]
        $currentUserScoped = [string]::Equals($taskUser, $currentUser,
            [StringComparison]::OrdinalIgnoreCase) -or
            [string]::Equals($bareTask, $bareCurrent,
            [StringComparison]::OrdinalIgnoreCase)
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
    if ([string]::IsNullOrWhiteSpace($ReportPath)) {
        if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
            throw 'LOCALAPPDATA is not set and no -ReportPath was given; skipping the file report.'
        }
        $ReportPath = Join-Path $env:LOCALAPPDATA 'OMNIX\logs\office-maintenance-task.json'
    }
    $resolvedReport = [IO.Path]::GetFullPath([Environment]::ExpandEnvironmentVariables($ReportPath.Trim().Trim('"')))
    $dir = Split-Path -Parent $resolvedReport
    if ($dir) { [void][IO.Directory]::CreateDirectory($dir) }
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $resolvedReport -Encoding UTF8
} catch { }

$report | ConvertTo-Json -Depth 6
if (-not $report.Pass) { exit 1 }
exit 0
