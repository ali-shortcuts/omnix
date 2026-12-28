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
if ([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA) -and -not [string]::IsNullOrWhiteSpace($env:USERPROFILE)) {
    $env:LOCALAPPDATA = Join-Path $env:USERPROFILE 'AppData\Local'
}

# Serialize install/remove across installer + manual runs.
$script:taskMutex = New-Object System.Threading.Mutex(
    $false, 'Local\OMNIX-Maintenance-Task')
$script:taskMutexHeld = $false
try { $script:taskMutexHeld = $script:taskMutex.WaitOne(30000) }
catch [System.Threading.AbandonedMutexException] {
    $script:taskMutexHeld = $true
}
if (-not $script:taskMutexHeld) {
    Write-Host '{"Pass":false,"Error":"Another OMNIX maintenance-task operation is running."}'
    exit 1
}
# With LOCALAPPDATA unset the ReportPath default collapses to the
# root-relative \OMNIX\logs path. Rebuild it from USERPROFILE, and
# fail closed when neither variable exists.
# Known folder first (matches src/installer): the env-derived
# default wrote into a split-brain tree when LOCALAPPDATA was
# overridden. An explicitly passed custom path is untouched.
$knownLocalAppData = [Environment]::GetFolderPath('LocalApplicationData')
# ui0907d27: fully-qualified (drive/UNC) only. IsPathRooted
# accepts a root-relative known folder, and a relative or
# drive-relative env LOCALAPPDATA/USERPROFILE rebuilt the
# report path relative to the logon cwd (split-brain tree).
if (-not [string]::IsNullOrWhiteSpace($knownLocalAppData) -and
    $knownLocalAppData -match '^[A-Za-z]:[\\/]|^\\\\' -and
    ($ReportPath -eq "$env:LOCALAPPDATA\OMNIX\logs\office-maintenance-task.json" -or $ReportPath -like '\*')) {
    $ReportPath = Join-Path $knownLocalAppData 'OMNIX\logs\office-maintenance-task.json'
}
if (($env:LOCALAPPDATA -notmatch '^[A-Za-z]:[\\/]|^\\\\') -and
    ($ReportPath -eq "$env:LOCALAPPDATA\OMNIX\logs\office-maintenance-task.json" -or $ReportPath -like '\*')) {
    if ($env:USERPROFILE -notmatch '^[A-Za-z]:[\\/]|^\\\\') {
        throw 'LOCALAPPDATA and USERPROFILE are both unset; cannot resolve the OMNIX report path.'
    }
    $ReportPath = Join-Path $env:USERPROFILE 'AppData\Local\OMNIX\logs\office-maintenance-task.json'
}

function ConvertFrom-ExtendedPath([string]$Path) {
    # Extended-length / device forms of the SAME folder
    # (\\?\UNC\server\share\OMNIX, \\?\C:\OMNIX, \\.\UNC\...)
    # must canonicalize to the plain form the installer wrote:
    # System.Uri throws on \\?\UNC\... (every logon scan failed),
    # and the task-action ownership token / manifest URI derived
    # from the extended form never matched the installer's, so
    # repair looped and uninstall stranded the registration.
    if ($Path -match '^\\\\[?.]\\UNC\\(.+)$') { return '\\' + $Matches[1] }
    if ($Path -match '^\\\\[?.]\\([A-Za-z]:\\.*)$') { return $Matches[1] }
    $Path
}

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
    $expanded = if ([IO.Path]::IsPathRooted($trimmed)) { $trimmed }
        else { [Environment]::ExpandEnvironmentVariables($trimmed) }
    if (-not [IO.Path]::IsPathRooted($trimmed) -and
        $expanded -match '(^|[\\/])%[^%\\/]+%') {
        throw "InstallDir contains an undefined environment variable: $trimmed"
    }
    ConvertFrom-ExtendedPath ([IO.Path]::GetFullPath($expanded))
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
        # Absence must be distinguished from query failure: with
        # SilentlyContinue an access/service error looked exactly
        # like "task absent" and removal false-passed (exit 0)
        # while the task remained. Only the not-found error is
        # absence; anything else fails closed via the catch below.
        $existing = $null
        try {
            $existing = Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction Stop
        } catch {
            if ($_.FullyQualifiedErrorId -notmatch 'CmdletizationQuery_NotFound' -and
                $_.Exception.Message -notmatch 'No MSFT_ScheduledTask objects found') {
                throw
            }
        }
        $report.Registered = ($null -ne $existing)
        $report.OwnedByThisInstall = Test-TaskBoundToThisInstall $existing
        $report.ActionBoundToInstalledScanner = $report.OwnedByThisInstall
        if ($null -ne $existing -and $report.OwnedByThisInstall) {
            # Stop a running instance first: unregistering alone lets it
            # finish and re-write registration + logs after the uninstall
            # sweep, resurrecting residue. "Not running" is fine; a
            # stop that fails while it keeps running is not -- poll
            # with a deadline and fail honestly instead of racing it.
            try { Stop-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction Stop } catch { }
            $deadline = [DateTime]::UtcNow.AddSeconds(30)
            while ([DateTime]::UtcNow -lt $deadline) {
                $state = $null
                try {
                    $state = (Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction Stop).State
                } catch {
                    if ($_.FullyQualifiedErrorId -match 'CmdletizationQuery_NotFound' -or
                        $_.Exception.Message -match 'No MSFT_ScheduledTask objects found') {
                        $state = $null
                        break
                    }
                    throw
                }
                if ([string]$state -ne 'Running') { break }
                Start-Sleep -Milliseconds 250
            }
            if ([string]$state -eq 'Running') {
                throw 'Maintenance task instance is still running after Stop; refusing to unregister under it.'
            }
            Unregister-ScheduledTask -TaskName $taskName -TaskPath '\' -Confirm:$false -ErrorAction Stop
            $remaining = $null
            try {
                $remaining = Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction Stop
            } catch {
                if ($_.FullyQualifiedErrorId -notmatch 'CmdletizationQuery_NotFound' -and
                    $_.Exception.Message -notmatch 'No MSFT_ScheduledTask objects found') {
                    throw
                }
            }
            $report.Registered = ($null -ne $remaining)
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
        # Same absence-vs-error distinction as removal: a query
        # failure must not look like "no task" and let Register
        # -Force steal another installation's task.
        $existingTask = $null
        try {
            $existingTask = Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction Stop
        } catch {
            if ($_.FullyQualifiedErrorId -notmatch 'CmdletizationQuery_NotFound' -and
                $_.Exception.Message -notmatch 'No MSFT_ScheduledTask objects found') {
                throw
            }
        }
        if ($null -ne $existingTask -and -not (Test-TaskBoundToThisInstall $existingTask)) {
            $otherScanner = Get-TaskScannerPath $existingTask
            if ($otherScanner -and (Test-Path -LiteralPath $otherScanner -PathType Leaf)) {
                $report.Registered = $true
                throw "Maintenance task belongs to another OMNIX installation ($otherScanner) and was kept; this installation has no logon re-scan task."
            }
        }

        # SystemDirectory, not $env:SystemRoot: the exe path is
        # persisted in the task and replayed at every logon, so a
        # spoofed environment at install would plant an arbitrary
        # powershell.exe there.
        $exe = Join-Path ([Environment]::SystemDirectory) 'WindowsPowerShell\v1.0\powershell.exe'
        # Process-only RemoteSigned, exactly like the installer's own helper
        # launcher: without it the task (and the Start Menu rescan shortcut)
        # is dead on a default Windows client, whose execution policy is
        # Restricted. This changes no persistent policy, and a Group Policy
        # execution-policy setting still takes precedence over it.
        # Strip trailing backslashes before quoting: a root
        # InstallDir produced -InstallDir "C:\" -Quiet, where the
        # backslash-quote swallows -Quiet into the path.
        $quotedInstallDir = $InstallDir.TrimEnd('\')
        if ($quotedInstallDir -match '^[A-Za-z]:$') { $quotedInstallDir += '\.' }
        $taskArgs = '-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy RemoteSigned -File "' +
                $scriptPath + '" -InstallDir "' + $quotedInstallDir + '" -Quiet'
        $action = New-ScheduledTaskAction -Execute $exe -Argument $taskArgs

        $currentUser = [System.Security.Principal.WindowsIdentity]::GetCurrent().Name
        $trigger = New-ScheduledTaskTrigger -AtLogOn -User $currentUser
        $principal = New-ScheduledTaskPrincipal -UserId $currentUser -LogonType Interactive -RunLevel Limited
        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries `
            -StartWhenAvailable -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 5)

        Register-ScheduledTask -TaskName $taskName -TaskPath '\' -Action $action -Trigger $trigger -Principal $principal `
            -Settings $settings -Description 'OMNIX checks supported Excel/Word/PowerPoint registration for the current user after sign-in. No elevation, Trust Center or Office Resiliency changes; process-only RemoteSigned execution policy (Group Policy still wins).' -Force | Out-Null

        $created = Get-ScheduledTask -TaskName $taskName -TaskPath '\' -ErrorAction Stop
        $report.Registered = ($null -ne $created)
        $report.OwnedByThisInstall = Test-TaskBoundToThisInstall $created
        $report.ActionBoundToInstalledScanner = $report.OwnedByThisInstall
        # Exact Limited, not merely "not Highest": an empty/garbled
        # read-back passed the old inequality. The action executable
        # must also be the system PowerShell we registered -- the
        # scanner-path token alone would accept any other exe
        # carrying the same -File argument.
        $limited = ([string]$created.Principal.RunLevel -eq 'Limited')
        # Exactly one action: an extra powershell.exe action with
        # an arbitrary -Command previously passed beside ours.
        $executeOk = (@($created.Actions).Count -eq 1 -and
            [string]::Equals([string]@($created.Actions)[0].Execute, $exe,
                [StringComparison]::OrdinalIgnoreCase))
        # Read-back may be bare username, DOMAIN\user or a SID.
        # Compare exactly what the form allows: a SID against the
        # current SID, a qualified name against the full identity,
        # and only a BARE name against the bare current name. The
        # old bare-name comparison accepted OTHERDOMAIN\sameuser
        # (a different account) as current-user scoped.
        $currentSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $testUser = {
            param([string]$Candidate)
            if ([string]::IsNullOrWhiteSpace($Candidate)) { return $false }
            if ($Candidate -match '^S-1-') {
                return [string]::Equals($Candidate, $currentSid,
                    [StringComparison]::OrdinalIgnoreCase)
            }
            if ($Candidate.Contains('\')) {
                return [string]::Equals($Candidate, $currentUser,
                    [StringComparison]::OrdinalIgnoreCase)
            }
            return [string]::Equals($Candidate,
                ($currentUser -split '\\')[-1],
                [StringComparison]::OrdinalIgnoreCase)
        }
        $taskUser = [string]$created.Principal.UserId
        $currentUserScoped = & $testUser $taskUser
        # The logon trigger must be THIS user's too, not any
        # user's logon trigger left on the task.
        # One predicate: THIS user's logon trigger AND enabled.
        # Separate any-user/enabled checks certified a task whose
        # own trigger was disabled beside another user's enabled
        # one; State Unknown is not healthy either.
        $logonTrigger = (@($created.Triggers | Where-Object {
            $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' -and
            (& $testUser ([string]$_.UserId)) -and [bool]$_.Enabled
        }).Count -gt 0)
        $enabled = ([string]$created.State -ne 'Disabled')
        # A disabled task/trigger is a dead logon repair that
        # read-back previously certified as healthy; State must
        # be a live state (Unknown is not healthy either).
        $enabledOk = (([string]$created.State -in @('Ready','Running','Queued')) -and
            @($created.Triggers | Where-Object {
                $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' -and
                [bool]$_.Enabled
            }).Count -gt 0)
        $settingsOk = ([string]$created.Settings.MultipleInstances -eq 'IgnoreNew') -and
            ([string]$created.Settings.ExecutionTimeLimit -eq 'PT5M')
        # Same $testUser predicate as $logonTrigger: qualified,
        # bare and SID forms all read back in the wild. The old
        # inline form referenced $bareCurrent, which was never
        # defined -- under Set-StrictMode that threw (after the
        # task had already registered) whenever the trigger
        # UserId was not the exact qualified $currentUser.
        $triggerUserOk = (@($created.Triggers | Where-Object {
            $_.CimClass.CimClassName -eq 'MSFT_TaskLogonTrigger' -and
            (& $testUser ([string]$_.UserId))
        }).Count -gt 0)
        $report.Pass = [bool]($report.Registered -and $report.ActionBoundToInstalledScanner -and
            $limited -and $executeOk -and $enabledOk -and $currentUserScoped -and $logonTrigger -and
            $enabled -and $settingsOk -and $triggerUserOk)
        if (-not $report.Pass) {
            $report.Error = "Maintenance task read-back verification failed: bound=$($report.ActionBoundToInstalledScanner) limited=$limited execute=$executeOk enabledOk=$enabledOk currentUser=$currentUserScoped logonTrigger=$logonTrigger enabled=$enabled settings=$settingsOk triggerUser=$triggerUserOk."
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
} catch {
    # A swallowed write left a stale Pass=true report as the
    # evidence of record. Fail the run instead -- except the
    # intentional skip when LOCALAPPDATA is unset and no explicit
    # -ReportPath was given.
    if (-not [string]::IsNullOrWhiteSpace($ReportPath) -or
        -not [string]::IsNullOrWhiteSpace($env:LOCALAPPDATA)) {
        [Console]::Error.WriteLine("maintenance task report write failed: $($_.Exception.Message)")
        $report.Error = "report write failed: $($_.Exception.Message)"
        $report.Pass = $false
    }
}

$report | ConvertTo-Json -Depth 6
try { $script:taskMutex.ReleaseMutex() } catch { }
if (-not $report.Pass) { exit 1 }
exit 0
