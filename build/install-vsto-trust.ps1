[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$InstallDir,[Parameter(Mandatory=$true)][string]$HostNames,[switch]$Silent,[switch]$Uninstall)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
# Absolutize InstallDir first: the manifest path is handed to
# VSTOInstaller.exe while its WorkingDirectory IS InstallDir, so a
# relative InstallDir would be resolved twice (payload\payload\...)
# and deployment would fail on a manifest that exists. Quoted and
# %VAR% forms are normalized; empty/undefined-%VAR% fail closed.
$InstallDir=$InstallDir.Trim().Trim('"').Trim()
if([string]::IsNullOrWhiteSpace($InstallDir)){throw 'InstallDir is empty; pass the OMNIX installation directory.'}
if(-not [IO.Path]::IsPathRooted($InstallDir)){$InstallDir=[Environment]::ExpandEnvironmentVariables($InstallDir);if($InstallDir -match '(^|[\\/])%[^%\\/]+%'){throw "InstallDir contains an undefined environment variable: $InstallDir"}}
$InstallDir=[IO.Path]::GetFullPath($InstallDir)
# Known folder first (matches src/installer): an overridden
# LOCALAPPDATA env var wrote logs into a split-brain tree the
# uninstaller never sweeps.
$knownLocalAppData=[Environment]::GetFolderPath('LocalApplicationData')
# ui0837d27: env LOCALAPPDATA fully qualified (drive/UNC) only, else app logs fallback.
$logRoot=if(-not [string]::IsNullOrWhiteSpace($knownLocalAppData) -and $knownLocalAppData -match '^[A-Za-z]:[\\/]|^\\\\'){Join-Path $knownLocalAppData 'OMNIX\logs'}elseif([string]::IsNullOrWhiteSpace($env:LOCALAPPDATA) -or $env:LOCALAPPDATA -notmatch '^[A-Za-z]:[\\/]|^\\\\'){Join-Path $InstallDir 'logs'}else{Join-Path $env:LOCALAPPDATA 'OMNIX\logs'}
[void][IO.Directory]::CreateDirectory($logRoot)
$scriptStart=Get-Date

# Install mode (default): Microsoft VSTOInstaller /Install per host, which
# owns the deployment trust prompt. Uninstall mode (-Uninstall, called by
# the OMNIX uninstaller before files/registry are removed): the same
# Microsoft tool removes the ClickOnce-cache deployment and its VSTO
# inclusion-list trust entry, so no dual-deployment residue remains.
# Every requested host is attempted even when an earlier host fails; the
# failures are aggregated into one diagnostic and exit 10.
#
# Diagnostics only: report whether the publisher certificate shipped beside
# the manifests (OMNIX.cer) is present in the stores Microsoft documents for
# promptless ClickOnce/VSTO deployment. This helper never imports, removes,
# or otherwise changes any certificate store; trust remains owned by
# Microsoft VSTOInstaller (interactive prompt) or by an administrator who
# pre-trusts the publisher before a silent deployment.
function Get-PublisherStoreState {
    try {
        $cerPath=Join-Path $InstallDir 'OMNIX.cer'
        if(-not(Test-Path -LiteralPath $cerPath -PathType Leaf)){return 'publisherCert=absent'}
        $cert=New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
        $parts=@("publisherThumbprint=$($cert.Thumbprint)")
        foreach($location in @('CurrentUser','LocalMachine')) {
            foreach($storeName in @('TrustedPublisher','Root')) {
                $present='unknown'
                $store=New-Object System.Security.Cryptography.X509Certificates.X509Store($storeName,$location)
                try {
                    $store.Open('ReadOnly')
                    $found=$store.Certificates.Find('FindByThumbprint',$cert.Thumbprint,$false)
                    $present=if($found.Count -gt 0){'yes'}else{'no'}
                } catch { $present='unknown' } finally { $store.Close() }
                $parts+=("$location\$storeName=$present")
            }
        }
        return ($parts -join ' ')
    } catch { return 'publisherCert=unreadable' }
}

# Microsoft logs the exact deployment exception to the Application event log
# (source "VSTO 4.0", event ID 4096) when installation fails. Surface the
# newest such entry from this run so a bare VSTOInstaller exit code (the
# documented codes are -100..-500; anything else is an unmapped failure)
# still carries its root cause into vsto-deployment.log / Setup's log.
function Get-VstoEventDetail {
    try {
        $events=@(Get-WinEvent -FilterHashtable @{LogName='Application';ProviderName='VSTO 4.0';Id=4096;StartTime=$scriptStart.AddMinutes(-2)} -MaxEvents 3 -ErrorAction Stop)
        foreach($event in $events) {
            $message=([string]$event.Message -replace '\s+',' ').Trim()
            if($message){
                if($message.Length -gt 900){$message=$message.Substring(0,900)}
                return " VSTO event 4096: $message"
            }
        }
    } catch { }
    return ''
}

# Diagnostics only: who signed the deployment manifest, and does every file
# the application manifest lists actually exist beside it? "Cert in all
# stores" proves nothing if the manifest signer is a different cert or a
# listed file is missing from the payload (both give a generic -1).
function Get-ManifestDetail {
    param([string]$ManifestPath,[string]$OfficeName)
    try {
        [xml]$deploy=Get-Content -LiteralPath $ManifestPath -Raw
        $ns=New-Object System.Xml.XmlNamespaceManager($deploy.NameTable)
        $ns.AddNamespace('asmv2','urn:schemas-microsoft-com:asm.v2')
        $ns.AddNamespace('co','urn:schemas-microsoft-com:clickonce.v1')
        $identity=$deploy.SelectSingleNode('//co:publisherIdentity',$ns)
        $parts=@()
        if($identity){$parts+=("manifestPublisher=$($identity.GetAttribute('name')) issuerKeyHash=$($identity.GetAttribute('issuerKeyHash'))")}
        else{$parts+='manifestPublisher=absent'}
        $appManifest=Join-Path $InstallDir ("OMNIX.$OfficeName.dll.manifest")
        if(Test-Path -LiteralPath $appManifest -PathType Leaf){
            [xml]$app=Get-Content -LiteralPath $appManifest -Raw
            $missing=@()
            foreach($node in $app.SelectNodes('//*[local-name()="dependentAssembly" or local-name()="file"]')){
                $codebase=$node.GetAttribute('codebase')
                if(-not $codebase){$codebase=$node.GetAttribute('name')}
                if($codebase -and -not (Test-Path -LiteralPath (Join-Path $InstallDir $codebase) -PathType Leaf)){$missing+=$codebase}
            }
            if($missing.Count -gt 0){$parts+=("manifestMissingFiles=" + ($missing -join ','))}else{$parts+='manifestMissingFiles=none'}
        } else { $parts+='appManifest=absent' }
        return ' ' + ($parts -join ' ')
    } catch { return ' manifestDetail=unreadable' }
}

# Identity gate for the deployment installer we are about to execute:
# the registry InstallerPath candidate was trusted as any rooted path
# with any file name, so a planted/stale value ran an arbitrary exe
# as the "Microsoft" installer. The real tool is always
# <CommonFiles>\Microsoft Shared\VSTO\<ver>\VSTOInstaller.exe on a
# local drive; anything else (other name/folder, UNC) is rejected
# and the CommonProgramFiles fallback candidates get the same check.
function Test-VstoInstallerIdentity {
    param([string]$Path)
    if([string]::IsNullOrWhiteSpace($Path)){return $false}
    if($Path -notmatch '^[A-Za-z]:\\'){return $false}
    if([IO.Path]::GetFileName($Path) -ne 'VSTOInstaller.exe'){return $false}
    if($Path.IndexOf('\Microsoft Shared\VSTO\',[StringComparison]::OrdinalIgnoreCase) -lt 0){return $false}
    # Path shape alone is not identity: the fallback candidates are
    # built from CommonProgramFiles environment variables, which a
    # launching process can point at a user-writable folder holding
    # a planted "...\Microsoft Shared\VSTO\10.0\VSTOInstaller.exe".
    # The real tool is Authenticode-signed by Microsoft (same check
    # build.bat applies to nuget.exe and the installer applies to
    # the downloaded VSTO redistributable); anything else is not
    # executed. A candidate that fails falls through to the next.
    try {
        $signature=Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop
        if($null -eq $signature.SignerCertificate){return $false}
        if($signature.SignerCertificate.Subject -notmatch '(^|,\s*)O=Microsoft Corporation(,|$)'){return $false}
        if($signature.Status -eq 'Valid'){return $true}
        # Status alone rejected the real tool in CI (exists=True
        # identity=False at the canonical Program Files path): a
        # revocation-offline or catalog-chain status is not proof of
        # a planted binary, and a self-signed lookalike with
        # O=Microsoft Corporation must still never run. Accept only
        # when the signer chain builds to a Microsoft root with no
        # failure beyond revocation being unknown/offline.
        $chain=New-Object System.Security.Cryptography.X509Certificates.X509Chain
        try {
            $chain.ChainPolicy.RevocationMode=[System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
            # Round 16: NoCheck alone still left Build()=$false on
            # the real tool (identity=False again in round 15):
            # with revocation unchecked, every element reports
            # RevocationStatusUnknown and Build fails unless the
            # Ignore*RevocationUnknown flags say that is the one
            # tolerated unknown. The status allowlist + trusted
            # Microsoft-root check below remain the gate, so a
            # self-signed O=Microsoft lookalike (untrusted root,
            # chain length 1) still never runs.
            $chain.ChainPolicy.VerificationFlags=([System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreNotTimeNested -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreNotTimeValid -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreEndRevocationUnknown -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreCertificateAuthorityRevocationUnknown -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreRootRevocationUnknown)
            if(-not $chain.Build($signature.SignerCertificate)){return $false}
            foreach($status in $chain.ChainStatus){
                if($status.Status -notin @(
                    [System.Security.Cryptography.X509Certificates.X509ChainStatusFlags]::NoError,
                    [System.Security.Cryptography.X509Certificates.X509ChainStatusFlags]::RevocationStatusUnknown,
                    [System.Security.Cryptography.X509Certificates.X509ChainStatusFlags]::OfflineRevocation,
                    # A timestamped signature outlives the signer
                    # certificate; chain.Build checks the cert at
                    # wall-clock time, not signing time. The
                    # Microsoft-root requirement below is the gate.
                    [System.Security.Cryptography.X509Certificates.X509ChainStatusFlags]::NotTimeValid,
                    [System.Security.Cryptography.X509Certificates.X509ChainStatusFlags]::NotTimeNested)){return $false}
            }
            if($chain.ChainElements.Count -lt 2){return $false}
            $root=$chain.ChainElements[$chain.ChainElements.Count-1].Certificate
            if($root.Thumbprint -eq $signature.SignerCertificate.Thumbprint){return $false}
            return ($root.Subject -match '(^|,\s*)O=Microsoft Corporation(,|$)' -or
                $root.Subject -match 'CN=Microsoft Root Certificate Authority(,|$)')
        } finally { $chain.Dispose() }
    } catch { return $false }
}

# Probe detail for the not-found diagnostic: name the exact signature
# status/subject instead of a bare identity=False (CI round 14).
function Get-VstoInstallerIdentityDetail {
    param([string]$Path)
    try {
        $signature=Get-AuthenticodeSignature -LiteralPath $Path -ErrorAction Stop
        $subject=if($null -ne $signature.SignerCertificate){$signature.SignerCertificate.Subject}else{'none'}
        $detail=' sigStatus=' + $signature.Status + ' signer=' + $subject
        try {
            $version=[Diagnostics.FileVersionInfo]::GetVersionInfo($Path)
            $detail+=' product=' + $version.ProductVersion + ' company=' + $version.CompanyName
        } catch { }
        if($null -ne $signature.SignerCertificate -and $signature.Status -ne 'Valid'){
            $chain=New-Object System.Security.Cryptography.X509Certificates.X509Chain
            try {
                $chain.ChainPolicy.RevocationMode=[System.Security.Cryptography.X509Certificates.X509RevocationMode]::NoCheck
                $chain.ChainPolicy.VerificationFlags=([System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreNotTimeNested -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreNotTimeValid -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreEndRevocationUnknown -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreCertificateAuthorityRevocationUnknown -bor [System.Security.Cryptography.X509Certificates.X509VerificationFlags]::IgnoreRootRevocationUnknown)
                $built=$chain.Build($signature.SignerCertificate)
                $statuses=@($chain.ChainStatus | ForEach-Object { $_.Status.ToString() }) -join '+'
                $rootSubject=if($chain.ChainElements.Count -gt 0){$chain.ChainElements[$chain.ChainElements.Count-1].Certificate.Subject}else{'none'}
                $detail+=' chainBuilt=' + $built + ' chainLen=' + $chain.ChainElements.Count + ' chainStatus=' + $statuses + ' root=' + $rootSubject
            } catch { $detail+=' chainStatus=error:' + $_.Exception.Message }
            finally { $chain.Dispose() }
        }
        return $detail
    } catch { return (' sigStatus=error:' + $_.Exception.Message) }
}

try {
    # Session-scoped like the installer's IsProcessRunning: Office in
    # another user's RDP session must not block this session.
    if(Get-Process EXCEL,WINWORD,POWERPNT -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq [Diagnostics.Process]::GetCurrentProcess().SessionId }){throw 'Close Office before installing add-ins.'}
    # Microsoft's deployment installer owns its trust prompt. Never import a root certificate.
    $candidates=@()
    foreach($view in @([Microsoft.Win32.RegistryView]::Registry64,[Microsoft.Win32.RegistryView]::Registry32)) {
        $base=[Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine,$view)
        try {
            foreach($version in @('v4','v4R')) {
                $key=$base.OpenSubKey('SOFTWARE\Microsoft\VSTO Runtime Setup\'+$version)
                if($null -ne $key){try{$candidate=[Environment]::ExpandEnvironmentVariables(([string]$key.GetValue('InstallerPath')).Trim().Trim('"'));# ui1007d27: root-relative registry path resolved on the current drive (planted VSTOInstaller); fully-qualified only.
                if($candidate -and $candidate -match '^[A-Za-z]:[\\/]|^\\\\'){$candidates+=$candidate}}finally{$key.Dispose()}}
            }
        }finally{$base.Dispose()}
    }
    foreach($folder in @($env:CommonProgramW6432,$env:CommonProgramFiles,${env:CommonProgramFiles(x86)})) {
        # ui1007d27: relative CommonProgramFiles env folder planted VSTOInstaller in cwd; fully-qualified only.
        if($folder -and $folder -match '^[A-Za-z]:[\\/]|^\\\\'){$candidates+=(Join-Path $folder 'Microsoft Shared\VSTO\10.0\VSTOInstaller.exe')}
    }
    # Setup runs this helper in 32-bit PowerShell (Inno {sys} is
    # SysWOW64), where CommonProgramFiles* can resolve differently
    # than the 64-bit harness that verified the runtime registry:
    # also probe the canonical Common Files locations derived from
    # Program Files roots. Identity gate still applies to every
    # candidate, so a planted copy is never executed.
    foreach($root in @($env:ProgramW6432,${env:ProgramFiles(x86)},$env:ProgramFiles)) {
        if($root){$candidates+=(Join-Path $root 'Common Files\Microsoft Shared\VSTO\10.0\VSTOInstaller.exe')}
    }
    # Known-folder roots come from the shell-folder registry, not
    # process environment a launcher can redirect: probe them too
    # so the canonical tool is found even with spoofed env vars.
    foreach($folder in @([Environment]::GetFolderPath('CommonProgramFiles'),[Environment]::GetFolderPath('CommonProgramFilesX86'))) {
        if($folder){$candidates+=(Join-Path $folder 'Microsoft Shared\VSTO\10.0\VSTOInstaller.exe')}
    }
    $candidates=@($candidates | Select-Object -Unique)
    $installer=$candidates | Where-Object {(Test-Path -LiteralPath $_ -PathType Leaf) -and (Test-VstoInstallerIdentity $_)} | Select-Object -First 1
    if(-not $installer){
        $probe=@($candidates | ForEach-Object {
            $exists=Test-Path -LiteralPath $_ -PathType Leaf
            $_ + ' exists=' + $exists + $(if($exists){' identity=' + (Test-VstoInstallerIdentity $_) + (Get-VstoInstallerIdentityDetail $_)}else{''})
        }) -join '; '
        throw ('Microsoft VSTOInstaller.exe was not found. Repair the VSTO Runtime. Candidates: ' + $probe)
    }
    $failures=@()
    foreach($officeName in $HostNames.Split(',')) {
      try {
        if($officeName -notin @('Excel','Word','PowerPoint')){throw 'Unsupported Office host.'}
        $manifest=Join-Path $InstallDir ("OMNIX.$officeName.vsto")
        if(-not(Test-Path -LiteralPath $manifest -PathType Leaf)){throw "Missing $officeName manifest."}
        $verb=if($Uninstall){'/Uninstall'}else{'/Install'}
        $arguments=$verb+' "'+$manifest+'"'
        if($Silent -or $Uninstall){$arguments+=' /Silent'}
        # Launch via ProcessStartInfo so the argument string reaches
        # VSTOInstaller.exe exactly as written (Start-Process re-quotes its
        # -ArgumentList and Windows PowerShell 5.1 can lose the ExitCode of
        # a fast-exiting child). Capture stdout/stderr asynchronously so a
        # silent deployment failure carries its exact error instead of a
        # bare exit code. Bounded wait: an unbounded wait lets a stuck
        # deployment (e.g. a trust dialog in a session that cannot show it)
        # hang Setup forever in ssPostInstall with no diagnostic. 180s per
        # host is far above a healthy local deployment; on expiry kill the
        # whole tree (a dfsvc grandchild can hold the ClickOnce cache lock)
        # and fail with a specific message.
        $startInfo=New-Object System.Diagnostics.ProcessStartInfo
        $startInfo.FileName=$installer
        $startInfo.Arguments=$arguments
        $startInfo.WorkingDirectory=$InstallDir
        $startInfo.UseShellExecute=$false
        $startInfo.CreateNoWindow=$true
        $startInfo.RedirectStandardOutput=$true
        $startInfo.RedirectStandardError=$true
        $process=New-Object System.Diagnostics.Process
        $process.StartInfo=$startInfo
        [void]$process.Start()
        $outTask=$process.StandardOutput.ReadToEndAsync()
        $errTask=$process.StandardError.ReadToEndAsync()
        if(-not $process.WaitForExit(180000)){
            # Kill descendants first, then the root, and wait: a
            # dying dfsvc grandchild could write ClickOnce/inclusion
            # state after uninstall's sweep and verify. No external
            # kill tool: command policy on locked-down machines
            # blocks the external kill tool, leaving the tree alive.
            function Stop-OmnixTree([int]$RootId){
                try{Get-CimInstance Win32_Process -Filter ("ParentProcessId="+$RootId) -ErrorAction Stop | ForEach-Object{Stop-OmnixTree ([int]$_.ProcessId); try{Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop}catch{}}}catch{}
            }
            Stop-OmnixTree $process.Id
            try{$process.Kill()}catch{}
            try{[void]$process.WaitForExit(10000)}catch{}
            throw "Microsoft VSTO deployment for $officeName did not exit within 180 seconds and was stopped (installer=$installer manifest=$manifest). Review its deployment/trust error; security policy was not changed."
        }
        $exitCode=$process.ExitCode
        # dfsvc may inherit the redirected handles and keep the pipes open
        # after VSTOInstaller exits; never block indefinitely on the readers.
        try{[void][System.Threading.Tasks.Task]::WaitAll(@($outTask,$errTask),5000)}catch{}
        if($exitCode -ne 0){
            $detail=''
            foreach($task in @($errTask,$outTask)){
                if($task.IsCompleted -and -not $task.IsFaulted){
                    $text=([string]$task.Result -replace '\s+',' ').Trim()
                    if($text){$detail+=' '+$text}
                }
            }
            if($detail.Length -gt 600){$detail=$detail.Substring(0,600)}
            $eventDetail=Get-VstoEventDetail
            $storeState=Get-PublisherStoreState
            $manifestDetail=Get-ManifestDetail -ManifestPath $manifest -OfficeName $officeName
            throw "Microsoft VSTO deployment for $officeName returned $exitCode (0x$($exitCode.ToString('X8'))) installer=$installer manifest=$manifest silent=$([bool]$Silent) uninstall=$([bool]$Uninstall) $storeState.$manifestDetail$detail$eventDetail Review its deployment/trust error; security policy was not changed."
        }
      } catch {
        # Attempt every host: one host's trust refusal must not leave the
        # other hosts undeployed (install) or their residue behind
        # (uninstall). Aggregate and report once at the end.
        $failures+=($_.Exception.Message)
      }
    }
    if($failures.Count -gt 0){throw ($failures -join ' | ')}
    if($Uninstall){'Microsoft VSTO deployment removed.' | Set-Content -LiteralPath (Join-Path $logRoot 'vsto-deployment.log') -Encoding UTF8}
    else{'Microsoft VSTO deployment succeeded.' | Set-Content -LiteralPath (Join-Path $logRoot 'vsto-deployment.log') -Encoding UTF8}
    exit 0
}catch {
    # -Encoding UTF8: PS 5.1 Set-Content defaults to ASCII and
    # mangled non-ASCII paths in the failure message to '?'.
    $_.Exception.Message | Set-Content -LiteralPath (Join-Path $logRoot 'vsto-deployment.log') -Encoding UTF8
    Write-Error $_ -ErrorAction Continue
    exit 10
}
