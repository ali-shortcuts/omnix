; ============================================================================
; OMNIX — per-user native Office installer
;
; Microsoft-documented VSTO discovery path used by this installer:
;   HKCU\Software\Microsoft\Office\<Application>\Addins\OMNIX
;
; IMPORTANT:
;   * Do NOT put VSTO registration under Office\16.0\... or Office\15.0\...
;   * Hard gate (Lite + Offline): Windows 10/11 build >= 10240 and
;     Office 2013+ with positive version evidence; older Office found
;     side-by-side only warns. Registration is version-agnostic, so the
;     add-in's runtime gate keeps OMNIX passive inside the older host.
;   * Detect actual Excel/Word/PowerPoint executables before registration.
;   * Register only OMNIX-owned keys.
;   * Never clear Office Resiliency/DisabledItems/CrashingAddinList.
;   * Never change Trust Center or bypass Office policy.
; ============================================================================

#define MyAppName "OMNIX"
#ifndef MyAppVersion
  #define MyAppVersion "0.2"
#endif
#define MyAppPublisher "Mr Ali"

; Two variants from this one script (see docs/SIZE-AUDIT.md):
;   Lite    (default)        OMNIX-Setup-<ver>-Lite.exe
;           No bundled VSTO Runtime. Only if the runtime check fails does
;           Setup download vstor_redist.exe (~39.9 MB) from Microsoft,
;           after a consent prompt in non-silent installs.
;   Offline (/DOfflineBundle) OMNIX-Setup-<ver>-Offline.exe
;           Bundles payload\vstor_redist.exe; needs no network at install.
; CI pins the expected SHA-256 of the Microsoft download with
; /DVstoSha256=<hex> (computed from its signature-verified copy), and
; passes the version the same bare way (/DMyAppVersion=0.2-smoke).
; An ISCC /D<name>=<value> value is stored as a RAW string, not parsed
; as an ISPP expression (ISPP ParseDefinition: MakeStr(Value, V)), so
; it must NOT be quoted: /DMyAppVersion='0.2-smoke' makes the quote
; characters part of the value, and every {#...} emission then carries
; them literally -- in [Code] the appVersion line expanded to
; '... "v'0.2-smoke",' and Pascal Script aborted ("comma expected",
; PR209 windows-smoke lines 175, then 187 after a Copy()-based
; normalization that could not help because the quotes are content,
; not syntax). When the hash define is empty, the downloaded file is
; still Authenticode-checked for a valid Microsoft signer before it
; is launched.
#ifndef VstoSha256
  #define VstoSha256 ""
#endif
; Normalize both command-line values once, here, by stripping any
; quote characters a caller may have wrapped them in; the in-script
; double-quoted defaults above are already bare text. Every use site
; below emits only the *Text form, so [Setup] version/filename and
; [Code] Pascal strings stay quote-free either way.
#define MyAppVersionText StringChange(StringChange(MyAppVersion, "'", ""), '"', '')
#define VstoSha256Text StringChange(StringChange(VstoSha256, "'", ""), '"', '')
#ifdef OfflineBundle
  #define VariantSuffix "-Offline"
#else
  #define VariantSuffix "-Lite"
#endif
; Same official Microsoft URL CI downloads the redistributable from.
#define VstoDownloadUrl "https://download.microsoft.com/download/8/6/4/8641e164-7796-4b34-81c7-30d24a5bd533/vstor_redist.exe"

[Setup]
AppId={{D5F28A04-617E-4C29-8F5D-A014E8C6B537}
AppName={#MyAppName}
AppVersion={#MyAppVersionText}
AppVerName={#MyAppName} {#MyAppVersionText}
AppPublisher={#MyAppPublisher}
DefaultDirName={localappdata}\Programs\OMNIX
; Dir page disabled, so a previous custom /DIR must never silently
; become the default: without this, a smoke/custom install makes the
; next default silent install land in the old folder and
; Programs\\OMNIX is never created (round-13 windows-smoke).
UsePreviousAppDir=no
DisableDirPage=yes
DefaultGroupName=OMNIX
DisableProgramGroupPage=yes
OutputDir=Output
OutputBaseFilename=OMNIX-Setup-{#MyAppVersionText}{#VariantSuffix}
SetupIconFile=..\build\omni.ico
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; /SILENT and /VERYSILENT must be unattended: without this, plain
; silent runs still showed the "This will install..." startup
; prompt unless /SP- was passed, hanging scripted installs (ui2207).
DisableStartupPrompt=yes
PrivilegesRequired=lowest
; Per-user only, deliberately NO PrivilegesRequiredOverridesAllowed: the
; dialog/command-line override would let Setup run in admin install mode
; (possibly as a different account), which would put {localappdata}, the
; HKCU VSTO registration, the maintenance task and the uninstall entry
; under that other account while Office runs as the real user — the tab
; would never appear for them. The only elevation in this installer is
; the separate Microsoft VSTO Runtime prerequisite (ShellExec 'runas').
CloseApplications=no
; One Setup at a time: a second launch (double click, or the in-app
; updater plus a manual run) must not race the first over the same
; payload/registration. Inno shows its standard already-running box.
SetupMutex=OMNIX-Setup-SingleInstance
UninstallDisplayIcon={app}\OMNIX.Excel.dll
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

; Compatibility-gate messages. The installer UI language stays English
; (existing setup), so each message carries a short English line and a
; short Persian line — whichever the user reads, the requirement is clear.
[CustomMessages]
english.CompatWindowsTooOld=OMNIX requires Windows 10 or 11 (build 10240 or newer). Setup will exit.%nOMNIX به Windows 10 یا 11 (بیلد 10240 یا جدیدتر) نیاز دارد. نصب متوقف می‌شود.
english.CompatOfficeTooOld=OMNIX requires Office 2013 or newer. An older Office was detected, so Setup will exit.%nOMNIX به Office 2013 یا جدیدتر نیاز دارد. نسخه قدیمی Office یافت شد، پس نصب متوقف می‌شود.
english.CompatOfficeNotFound=OMNIX requires Office 2013 or newer (Excel, Word or PowerPoint).%nOMNIX به Office 2013 یا جدیدتر (Excel، Word یا PowerPoint) نیاز دارد.
english.CompatOlderOfficeWarning=An older Office (before 2013) was also detected. OMNIX works only in Office 2013 or newer and stays inactive in the older Office.%nیک نسخه قدیمی Office (پیش از 2013) هم یافت شد. OMNIX فقط در Office 2013 یا جدیدتر کار می‌کند و در Office قدیمی غیرفعال می‌ماند.
english.CloseOfficeToUpdate=Close Excel, Word and PowerPoint to finish updating OMNIX, then choose Retry. Save your work first.%nChoose Cancel to stop; the downloaded installer stays in your Temp folder and Check for updates can start again.%nبرای پایان به‌روزرسانی OMNIX، Excel و Word و PowerPoint را ببندید و Retry را انتخاب کنید. اول کارتان را ذخیره کنید.
english.CloseOfficeBeforeUninstall=Close Excel, Word and PowerPoint before uninstalling OMNIX.%nبرای حذف OMNIX، اول Excel و Word و PowerPoint را ببندید.
english.OfficeOpenRetry=Close Excel, Word and PowerPoint to finish installing OMNIX, then choose Retry. Save your work first.%nExcel، Word و PowerPoint را ببند تا نصب OMNIX تمام شود، سپس Retry را انتخاب کن. اول کارت را ذخیره کن.
english.VstoSilentDownloadBlocked=Microsoft VSTO Runtime is missing and this silent install may not download and install it (about 39.9 MB) without consent. Run the Offline installer, or re-run with /OMNIXALLOWVSTODOWNLOAD /ALLOWVSTOINSTALL.%nMicrosoft VSTO Runtime نیست و این نصب بی‌صدا بدون اجازه آن را دانلود و نصب نمی‌کند (حدود 39.9 MB). نصب‌کنندهٔ آفلاین را اجرا کن یا با /OMNIXALLOWVSTODOWNLOAD /ALLOWVSTOINSTALL دوباره اجرا کن.
english.DowngradeBlocked=A newer OMNIX version is already installed. Setup will not downgrade it. Re-run with /OMNIXALLOWDOWNGRADE only if you really want the older version.%nنسخهٔ جدیدتر OMNIX از پیش نصب است. نصب آن را پایین نمی‌آورد. فقط اگر واقعاً نسخهٔ قدیمی را می‌خواهی با /OMNIXALLOWDOWNGRADE دوباره اجرا کن.
english.VerificationFailed=OMNIX files were installed, but Office add-in verification FAILED.%nفایل‌های OMNIX نصب شد، اما بررسی افزونهٔ Office ناموفق بود.
english.InstalledOk=OMNIX was installed and registered. Open Excel, Word or PowerPoint; the OMNIX Ribbon tab should load automatically.%nOMNIX نصب و ثبت شد. Excel، Word یا PowerPoint را باز کن؛ برگهٔ OMNIX باید خودکار بار شود.
english.TrustPending=OMNIX is installed and registered. One step remains: open Excel, Word or PowerPoint and choose Install when Office asks whether to trust OMNIX.%nOMNIX نصب و ثبت شد. یک گام مانده است: Excel، Word یا PowerPoint را باز کن و وقتی Office دربارهٔ اعتماد به OMNIX پرسید Install را انتخاب کن.
english.UninstallResidue=OMNIX uninstall finished, but some items could not be removed.%nحذف OMNIX تمام شد، اما بعضی موارد حذف نشد.
english.UninstallResidueFolders=Close Excel, Word and PowerPoint, then delete these folders manually:%nExcel، Word و PowerPoint را ببند و این پوشه‌ها را دستی حذف کن:
english.AdminBlock=OMNIX installs per user and must not be run as administrator for all users.%nClose Setup and run it normally (without "Run as administrator") while signed in as the user who uses Office.%nOMNIX برای هر کاربر جداگانه نصب می‌شود و نباید با دسترسی مدیر برای همه اجرا شود. Setup را ببندید و آن را عادی (بدون Run as administrator) با همان کاربری که از Office استفاده می‌کند اجرا کنید.
english.DifferentAccountBlock=OMNIX Setup is running as a different Windows account than the signed-in user who uses Office.%nClose Setup and run it normally (without "Run as administrator" / "Run as different user") while signed in as that user, so OMNIX registers in the right profile.%nOMNIX Setup با حساب Windows دیگری غیر از کاربر واردشده‌ای که از Office استفاده می‌کند اجرا شده است. Setup را ببندید و آن را عادی (بدون Run as administrator یا Run as different user) با همان کاربر اجرا کنید تا OMNIX در پروفایل درست ثبت شود.
english.InstallVerifyFailed=OMNIX files were installed, but Office add-in verification FAILED.%n%nSend this bug file complete for support:%nOMNIX نصب شد، اما بررسی افزونهٔ Office ناموفق بود. این فایل خطا را کامل برای پشتیبانی بفرستید:
english.InstalledFor=OMNIX was installed and registered for:%nOMNIX نصب و برای این‌ها ثبت شد:
english.InstallTrustPending=One step remains: open Excel, Word or PowerPoint and choose Install when Office asks whether to trust OMNIX. The OMNIX Ribbon tab then loads automatically. This is not a failed install.%nیک گام مانده است: Excel یا Word یا PowerPoint را باز کنید و وقتی Office دربارهٔ اعتماد به OMNIX پرسید، Install را انتخاب کنید. برگهٔ OMNIX خودکار بارگذاری می‌شود. این نصب ناموفق نیست.
english.InstallRestartNeeded=OMNIX was installed. Restart Windows before the first Office test because the Microsoft VSTO Runtime requested a restart.%nOMNIX نصب شد. پیش از نخستین آزمون Office، Windows را دوباره راه‌اندازی کنید؛ Microsoft VSTO Runtime خواستار راه‌اندازی دوباره شده است.
english.InstallFirstOpen=Open Excel, Word or PowerPoint. Office may ask whether to trust/install OMNIX the first time; choose Install. The OMNIX Ribbon tab should then load.%nExcel یا Word یا PowerPoint را باز کنید. شاید Office بار نخست دربارهٔ اعتماد/نصب OMNIX بپرسد؛ Install را انتخاب کنید. برگهٔ OMNIX باید بارگذاری شود.
english.InstallReady=Open Excel, Word or PowerPoint. The OMNIX Ribbon tab should load automatically.%nExcel یا Word یا PowerPoint را باز کنید. برگهٔ OMNIX باید خودکار بارگذاری شود.
english.CertResidue=OMNIX was uninstalled, but its development certificate could not be removed from the Windows certificate store. See the OMNIX uninstall log for details.%nOMNIX حذف شد، اما گواهی توسعهٔ آن از مخزن گواهی Windows حذف نشد. برای جزئیات، گزارش حذف OMNIX را ببینید.
english.UninstallResidueSaved=OMNIX uninstall finished, but some items could not be removed.%nDetails were saved to:%nحذف OMNIX تمام شد، اما بعضی موارد حذف نشدند. جزئیات در این فایل ذخیره شد:
english.UninstallResidueUnsaved=OMNIX uninstall finished, but some items could not be removed and the residue report could not be written to the Desktop:%nحذف OMNIX تمام شد، اما بعضی موارد حذف نشدند و گزارش بقایا روی Desktop نوشته نشد:
english.UninstallLockedFolders=OMNIX was uninstalled, but these OMNIX folders could not be deleted (a file is still in use). Close Excel, Word and PowerPoint, then delete them manually:%nOMNIX حذف شد، اما این پوشه‌های OMNIX حذف نشدند (فایلی هنوز در حال استفاده است). Excel و Word و PowerPoint را ببندید و آن‌ها را دستی حذف کنید:
english.ResidueReportHeader=OMNIX uninstall did not remove everything.%nClose Excel, Word and PowerPoint, restart Windows if asked, then delete the items below or reinstall and uninstall again.%nحذف OMNIX همه چیز را پاک نکرد. Excel و Word و PowerPoint را ببندید، اگر خواسته شد Windows را دوباره راه‌اندازی کنید، سپس موارد زیر را حذف کنید یا دوباره نصب و حذف کنید.
english.VstoDownloadPrompt=Microsoft VSTO Runtime is not installed.%n%nDownload it now from Microsoft (about 39.9 MB) and install it (administrator approval will be requested)?%nChoose No to cancel and use the Offline installer instead, which needs no download.%n%nMicrosoft VSTO Runtime نصب نیست. اکنون از Microsoft دانلود شود (حدود 39.9 MB)؟ برای لغو و استفاده از نصب‌کنندهٔ آفلاین، No را انتخاب کنید؛ آن دانلود نمی‌خواهد.
english.VstoBundledMissing=The bundled Microsoft VSTO Runtime is missing. Download a complete OMNIX installer.%nMicrosoft VSTO Runtime همراه نصب‌کننده نیست. یک نصب‌کنندهٔ کامل OMNIX دانلود کنید.
english.VstoBundledSignatureFailed=The bundled Microsoft VSTO Runtime failed signature verification and was not run. Download a complete OMNIX installer from the official release. The existing OMNIX installation was preserved.%nبررسی امضای Microsoft VSTO Runtime همراه نصب‌کننده ناموفق بود و اجرا نشد. نصب‌کنندهٔ کامل OMNIX را از انتشار رسمی دانلود کنید. نصب فعلی OMNIX حفظ شد.
english.VstoBundledSizeFailed=The bundled Microsoft VSTO Runtime has an unexpected size and was not run. Download a complete OMNIX installer from the official release. The existing OMNIX installation was preserved.%nاندازهٔ Microsoft VSTO Runtime همراه نصب‌کننده غیرمنتظره است و اجرا نشد. نصب‌کنندهٔ کامل OMNIX را از انتشار رسمی دانلود کنید. نصب فعلی OMNIX حفظ شد.
english.VstoDownloadDeclined=Microsoft VSTO Runtime is required but the download was declined. Run OMNIX-Setup-{#MyAppVersionText}-Offline.exe instead (no download needed), or install the runtime from Microsoft, then retry. The existing OMNIX installation was preserved.%nMicrosoft VSTO Runtime لازم است اما دانلود رد شد. به‌جای آن OMNIX-Setup-{#MyAppVersionText}-Offline.exe را اجرا کنید (دانلود نمی‌خواهد) یا Runtime را از Microsoft نصب و دوباره تلاش کنید. نصب فعلی OMNIX حفظ شد.
english.VstoDownloadFailed=Microsoft VSTO Runtime could not be downloaded from Microsoft. Check the Internet connection and retry, or run OMNIX-Setup-{#MyAppVersionText}-Offline.exe instead (no download needed). The existing OMNIX installation was preserved.%nMicrosoft VSTO Runtime از Microsoft دانلود نشد. اتصال اینترنت را بررسی و دوباره تلاش کنید یا OMNIX-Setup-{#MyAppVersionText}-Offline.exe را اجرا کنید (دانلود نمی‌خواهد). نصب فعلی OMNIX حفظ شد.
english.VstoDownloadUnusable=Microsoft VSTO Runtime download did not produce a usable file. Run OMNIX-Setup-{#MyAppVersionText}-Offline.exe instead (no download needed). The existing OMNIX installation was preserved.%nدانلود Microsoft VSTO Runtime فایل قابل‌استفاده‌ای نساخت. OMNIX-Setup-{#MyAppVersionText}-Offline.exe را اجرا کنید (دانلود نمی‌خواهد). نصب فعلی OMNIX حفظ شد.
english.VstoDownloadSignatureFailed=The downloaded Microsoft VSTO Runtime failed signature verification and was not run. Run OMNIX-Setup-{#MyAppVersionText}-Offline.exe instead (no download needed). The existing OMNIX installation was preserved.%nبررسی امضای Microsoft VSTO Runtime دانلودشده ناموفق بود و اجرا نشد. OMNIX-Setup-{#MyAppVersionText}-Offline.exe را اجرا کنید (دانلود نمی‌خواهد). نصب فعلی OMNIX حفظ شد.
english.PrepareAppDirBlocked=OMNIX cannot install because its install folder already contains other files and does not look like an OMNIX installation.%nMove your own files out of that folder (or rename the folder), then run OMNIX Setup again. Setup will not delete files it did not create.%nOMNIX نصب نمی‌شود، چون پوشهٔ نصب آن فایل‌های دیگری دارد و شبیه نصب OMNIX نیست. فایل‌های خودتان را از آن پوشه بیرون ببرید (یا نام پوشه را عوض کنید) و Setup را دوباره اجرا کنید. Setup فایل‌هایی را که خودش نساخته حذف نمی‌کند.
english.PrepareOfficeOpenCancelled=Installation cancelled while Office was open. Close Excel, Word and PowerPoint, then run OMNIX Setup again (or Check for updates inside OMNIX).%nنصب هنگام باز بودن Office لغو شد. Excel و Word و PowerPoint را ببندید و OMNIX Setup را دوباره اجرا کنید (یا داخل OMNIX بررسی به‌روزرسانی را بزنید).
english.PrepareDotNetRequired=Microsoft .NET Framework 4.8 or later is required. Install it from Microsoft, then run OMNIX Setup again.%nMicrosoft .NET Framework 4.8 یا جدیدتر لازم است. آن را از Microsoft نصب کنید و OMNIX Setup را دوباره اجرا کنید.
english.PrepareRestartForVsto=Restart Windows to finish installing Microsoft VSTO Runtime, then run OMNIX Setup again.%nبرای پایان نصب Microsoft VSTO Runtime، Windows را دوباره راه‌اندازی کنید و OMNIX Setup را دوباره اجرا کنید.
english.PrepareVstoStartFailed=Microsoft VSTO Runtime installation could not start or was cancelled. The existing OMNIX installation was preserved.%nنصب Microsoft VSTO Runtime شروع نشد یا لغو شد. نصب فعلی OMNIX حفظ شد.
english.PrepareVstoUnverifiedRestart=Microsoft reported success, but OMNIX cannot verify VSTO Runtime. Restart Windows once and retry. If verification still fails, repair Microsoft VSTO Runtime and inspect install-debug.log.%nMicrosoft موفقیت گزارش کرد اما OMNIX نمی‌تواند VSTO Runtime را بررسی کند. یک بار Windows را دوباره راه‌اندازی و تلاش کنید. اگر باز هم ناموفق بود، Microsoft VSTO Runtime را تعمیر و install-debug.log را بررسی کنید.
english.PrepareVstoUnverifiedAfterRestart=VSTO Runtime remains unverified after a recovery restart was requested. If you already restarted, repair Microsoft VSTO Runtime and inspect install-debug.log. Repeated restarts are not a confirmed fix. The existing installation was preserved.%nVSTO Runtime پس از درخواست راه‌اندازی دوبارهٔ بازیابی هنوز بررسی نشده است. اگر قبلاً دوباره راه‌اندازی کرده‌اید، Microsoft VSTO Runtime را تعمیر و install-debug.log را بررسی کنید. راه‌اندازی‌های پی‌درپی راه‌حل تأییدشده نیست. نصب فعلی حفظ شد.
english.PrepareVstoFailedExit=Microsoft VSTO Runtime installation failed (exit %1). The existing OMNIX installation was preserved.%nنصب Microsoft VSTO Runtime ناموفق بود (خروج %1). نصب فعلی OMNIX حفظ شد.
english.PrepareOfficeDetectFailed=OMNIX could not detect Microsoft Office: %1%nOMNIX نتوانست Microsoft Office را تشخیص دهد: %1
english.VstoDownloadingProgress=Downloading Microsoft VSTO Runtime... %1%%nدر حال دانلود Microsoft VSTO Runtime... %1٪
english.ReadyMemoOffline=Installer: Offline (Microsoft VSTO Runtime bundled; no download)%nنصب‌کننده: آفلاین (Microsoft VSTO Runtime همراه است؛ دانلود نمی‌خواهد)
english.ReadyMemoLite=Installer: Lite (Microsoft VSTO Runtime, about 39.9 MB, is downloaded from Microsoft only if it is missing)%nنصب‌کننده: Lite (Microsoft VSTO Runtime، حدود 39.9 MB، فقط اگر نباشد از Microsoft دانلود می‌شود)
english.ReadyMemoHosts=Office hosts detected: %1%nمیزبان‌های Office تشخیص‌داده‌شده: %1
english.ReadyMemoRegistration=VSTO registration: HKCU\Software\Microsoft\Office\<Host>\Addins\OMNIX%nثبت VSTO: HKCU\Software\Microsoft\Office\<Host>\Addins\OMNIX
english.ReadyMemoFolder=Install folder: %1%nپوشهٔ نصب: %1
english.VstoSilentOfflineConsent=Microsoft VSTO Runtime is required but a silent install cannot ask permission to install it. Re-run with /ALLOWVSTOINSTALL, or install the runtime from Microsoft first. The existing OMNIX installation was preserved.%nMicrosoft VSTO Runtime لازم است اما نصب خاموش نمی‌تواند اجازهٔ نصب آن را بگیرد. با /ALLOWVSTOINSTALL دوباره اجرا کنید یا Runtime را نخست از Microsoft نصب کنید. نصب موجود OMNIX حفظ شد.
english.ReadyMemoTask=Also created: a per-user logon maintenance task (repairs OMNIX registration at sign-in)%nهمچنین ساخته می‌شود: وظیفهٔ نگهداری ورود کاربر (ثبت OMNIX را هنگام ورود ترمیم می‌کند)
english.ReadyMemoModifyOnly=OMNIX modifies only its own add-in registration. Office Trust Center and Resiliency remain unchanged.%nOMNIX فقط ثبت افزونهٔ خودش را تغییر می‌دهد. Trust Center و Resiliency در Office بدون تغییر می‌مانند.

[Files]
Source: "payload\*"; DestDir: "{app}"; Flags: recursesubdirs createallsubdirs ignoreversion; Excludes: "vstor_redist.exe"
#ifdef OfflineBundle
  #if !FileExists(AddBackslash(SourcePath) + "payload\vstor_redist.exe")
    #error OfflineBundle requires payload\vstor_redist.exe (download it from Microsoft first); refusing to build a mislabelled Offline installer.
  #endif
; vstor_redist.exe is already a compressed Microsoft package; recompressing it
; gains ~nothing and only slows compilation, so store it as-is.
Source: "payload\vstor_redist.exe"; DestDir: "{tmp}"; Flags: dontcopy nocompression
#endif

[Icons]
Name: "{group}\Rescan Office Integration"; Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy RemoteSigned -File ""{app}\office-registration-maintenance.ps1"" -InstallDir ""{code:AppDirForCommandLine}"""; WorkingDir: "{app}"
Name: "{group}\Uninstall {#MyAppName}"; Filename: "{uninstallexe}"

; Upgrade hygiene: Inno Setup never removes files a newer payload no
; longer ships, so a helper staged by an old build would linger in the
; install folder forever. classify-dev-cert.ps1 runs at packaging time
; only (package.ps1) and is deliberately not staged any more; delete the
; stale copy an older install left behind. A vstor_redist.exe inside
; the app folder is likewise never the copy Setup runs (that lives in
; the temp folder) and must not linger as a stale, runnable
; prerequisite. InstallDelete runs as the first installation step and
; is not rolled back on cancel, so only provably dead files may be
; listed here -- never anything the surviving previous installation
; still needs.
[InstallDelete]
Type: files; Name: "{app}\classify-dev-cert.ps1"
Type: files; Name: "{app}\vstor_redist.exe"

[Code]
const
  CanonicalRegAddinsFmt = 'Software\Microsoft\Office\%0:s\Addins\OMNIX';
  LegacyRegAddinsFmt    = 'Software\Microsoft\Office\%0:s\%1:s\Addins\OMNIX';
  TrustedPubStore       = 'TrustedPublisher';
  RootStore             = 'Root';
  MaintenanceTaskName   = 'OMNIX Office Registration Maintenance';

var
  HostList: TStringList;
  OlderHostList: TStringList;
  HighestOfficeMajor: Integer;
  OlderOfficeDetected: Boolean;
  WindowsBuildDetected: Integer;
  InstallVerificationFailed: Boolean;
  InstallTrustPending: Boolean;
  VstoRestartNeeded: Boolean;
  MaintenanceTaskInstalled: Boolean;
  EvidenceFinalWritten: Boolean;
  MaintenanceTaskKeptForOtherInstall: Boolean;
  InstallEventSeq: Integer;
  DevCertThumbprintForVerify: String;
  PreviousDevCertThumbprint: String;
  UninstallResidueFound: Boolean;
  UninstallWarningCount: Integer;
  UninstallWarningText: String;
  JunctionResidueText: String;
  OfficeReopenWarned: Boolean;
  InstallSessionId: String;
  InstallRotationCount: Integer;
  { Set once, immediately before the final LocalAppData sweep in
    usPostUninstall, and never cleared: after that sweep any log
    write recreates LocalAppData OMNIX logs (install-debug.log /
    omnix-bugs.json) as uninstall residue. VerifyUninstallComplete
    runs after the sweep and its schtasks probe logs helper output
    via RunBoundedTool -> LogHelperOutput -> InstallLog, so every
    log writer must no-op once this is True. }
  InstallLogSuppressed: Boolean;
  RegSnapshot: TStringList;
  ProbeImageName: String;
  ProbeFound: Boolean;
  ProbeSawError: Boolean;
  ProbeNoMatch: Boolean;
  AppIdentityCaptured: Boolean;
  PreviousPayloadFiles: TStringList;
  UninstallPayloadFiles: TStringList;

#include "runtime-policy.iss"

{ --- Bug monitor: structured installer events -------------------------
  Every InstallLog line is also appended as one JSON object to
  %LOCALAPPDATA%\OMNIX\logs\install-events.jsonl, and omnix-bugs.json is
  created (never overwritten) so a sendable bug file exists even when the
  add-in never loads far enough to show its pane. The add-in/export merges
  and redacts these events; no API keys or document content exist here. }
function BugJsonEscape(const S: String): String;
var I: Integer; C: Char;
begin
  Result := '';
  for I := 1 to Length(S) do
  begin
    C := S[I];
    if C = '"' then Result := Result + '\"'
    else if C = '\' then Result := Result + '\\'
    else if C = #13 then Result := Result + '\r'
    else if C = #10 then Result := Result + '\n'
    else if C = #9 then Result := Result + '\t'
    else if Ord(C) < 32 then
      Result := Result + '\u' + Format('%.4x', [Ord(C)])
    else if Ord(C) > 127 then
      { SaveStringToFile is AnsiString: a literal Persian character
        became '?' on non-Persian codepages. JSON \u escapes are
        pure ASCII in the file and decode back exactly. }
      Result := Result + '\u' + Format('%.4x', [Ord(C)])
    else Result := Result + C;
  end;
end;

function BugSeverity(const Line: String): String;
var U: String;
begin
  U := Uppercase(Line);
  { Zero counters are success, wherever they sit: failed=0,
    errorCount=0, errors=0 must not classify as error (and must not
    mask a real failure elsewhere in the same line either, so strip
    them and classify what remains). }
  StringChange(U, 'FAILED=0', '');
  StringChange(U, 'ERRORCOUNT=0', '');
  StringChange(U, 'ERRORS=0', '');
  StringChange(U, 'ERROR=0', '');
  StringChange(U, '"ERROR":', '');
  if (Pos('FATAL', U) > 0) then Result := 'fatal'
  else if (Pos('ERROR', U) > 0) or
          (Pos('FAIL', U) > 0) or
          (Pos('BLOCK', U) > 0) then Result := 'error'
  else if (Pos('WARNING', U) > 0) or (Pos('WARN', U) > 0) or
          (Pos('SKIPPED', U) > 0) then Result := 'warning'
  else Result := 'info';
end;

function BugCategory(const Line: String): String;
begin
  if Pos('UNINSTALL', Uppercase(Line)) > 0 then Result := 'uninstall'
  else Result := 'install';
end;

function BugStatus(const Line: String): String;
var Sev: String;
begin
  Sev := BugSeverity(Line);
  if (Sev = 'error') or (Sev = 'fatal') then Result := 'failed'
  else if Sev = 'warning' then Result := 'warning'
  else Result := 'recorded';
end;

{ Fully-qualified path only (drive or UNC share): a
  root-relative or empty localappdata constant put Setup's
  own logs in a split-brain tree no sweep reaches
  (ui0907d27). }
function IsFullyQualifiedPath(const P: String): Boolean;
begin
  Result := ((Length(P) >= 3) and
             (P[2] = ':') and
             ((P[3] = '\') or (P[3] = '/')) and
             (((P[1] >= 'A') and (P[1] <= 'Z')) or
              ((P[1] >= 'a') and (P[1] <= 'z')))) or
            ((Length(P) >= 3) and
             (P[1] = '\') and (P[2] = '\') and
             (P[3] <> '\'));
end;

{ Setup log folder (ui0907d27): localappdata OMNIX logs
  when fully qualified, else the app logs fallback the
  exact-name sweeps already delete, else the localappdata
  form (nothing better exists that early). }
function InstallerLogDir(): String;
var
  LocalAppData, AppDir: String;
begin
  LocalAppData := ExpandConstant('{localappdata}');
  if IsFullyQualifiedPath(LocalAppData) then
    Result := LocalAppData + '\OMNIX\logs'
  else
  begin
    AppDir := ExpandConstant('{app}');
    if IsFullyQualifiedPath(AppDir) then
      Result := AppDir + '\logs'
    else
      Result := LocalAppData + '\OMNIX\logs';
  end;
end;

procedure EnsureBugMonitorFile(const LogDir: String);
var BugFile, BugFileLabel: String;
begin
  try
    BugFile := LogDir + '\omnix-bugs.json';
    { ui1007d27: the bugFile field named %LOCALAPPDATA% even
      when this file was created in the app-logs fallback;
      label the actual (redacted) location. }
    if Copy(LogDir, Length(LogDir) - 10, 11) = '\OMNIX\logs' then
      BugFileLabel := '%LOCALAPPDATA%\\OMNIX\\logs\\omnix-bugs.json'
    else
      BugFileLabel := 'app\\logs\\omnix-bugs.json';
    if not FileExists(BugFile) then
      SaveStringToFile(BugFile,
        '{' + #13#10 +
        '  "schema": 1,' + #13#10 +
        '  "kind": "omnix-bug-monitor",' + #13#10 +
        '  "app": "OMNIX",' + #13#10 +
        '  "appVersion": "v{#MyAppVersionText}",' + #13#10 +
        '  "createdLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
        '  "updatedLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
        '  "bugFile": "' + BugFileLabel + '",' + #13#10 +
        '  "privacy": "Redacted. No API keys, prompts or document content intentionally stored.",' + #13#10 +
        '  "environment": {},' + #13#10 +
        '  "droppedEvents": 0,' + #13#10 +
        '  "summary": {"eventCount": 1},' + #13#10 +
        '  "events": [{' + #13#10 +
        '    "tsLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
        '    "seq": 0, "sessionId": "installer-' +
        GetDateTimeString('yyyymmddhhnnsszzz', '-', ':') +
        '", "traceId": "no-trace",' + #13#10 +
        '    "severity": "info", "category": "install",' + #13#10 +
        '    "operation": "installer_started", "status": "start",' + #13#10 +
        '    "summary": "install/installer_started start",' + #13#10 +
        '    "durationMs": 0, "host": "", "officeVersion": "",' + #13#10 +
        '    "message": "OMNIX installer started; full installer events are in install-events.jsonl and merged into the About bug report."' + #13#10 +
        '  }]' + #13#10 +
        '}' + #13#10, False);
  except
  end;
end;

{ Case-insensitive replace for sendable-event redaction: Windows
  paths are case-insensitive, so C:\USERS\ALI leaked past a
  case-sensitive StringChange of the profile/username (ui0437). }
function ReplaceCI(const S, FromText, ToText: String): String;
var
  Hay, Needle: String;
  At: Integer;
begin
  Result := S;
  if (FromText = '') or (S = '') then exit;
  Needle := LowerCase(FromText);
  { Search advances past each replacement: rescanning from
    the start looped forever when the replacement itself
    contained the needle (a username literally named
    %USERNAME% hung Setup on the first log line). }
  At := 1;
  while At <= Length(Result) do
  begin
    Hay := LowerCase(Copy(Result, At, Length(Result)));
    if Pos(Needle, Hay) = 0 then break;
    At := At + Pos(Needle, Hay) - 1;
    Result := Copy(Result, 1, At - 1) + ToText +
      Copy(Result, At + Length(FromText), Length(Result));
    At := At + Length(ToText);
  end;
end;

{ Redact a profile path in every form it reaches a log line:
  backslash, forward-slash URI (file:///C:/Users/<name>/...) and
  the percent-encoded-space URI variant. Backslash-only
  redaction leaked the username through manifest URIs. }
{ Percent-encoded UTF-8 form of a slash path, mirroring
  ManifestUriEncoded: a Persian username reaches the sendable
  events file as %D8%B9%D9%84%DB%8C and decodes straight back,
  so redacting only the literal/%20 forms leaked it. }
procedure AppendRedactPercentByte(var Encoded: String;
  const B: Integer);
begin
  Encoded := Encoded + '%' + Format('%.2x', [B]);
end;

procedure AppendRedactPercentUtf8(var Encoded: String;
  const Cp: Integer);
begin
  if Cp < $80 then AppendRedactPercentByte(Encoded, Cp)
  else if Cp < $800 then
  begin
    AppendRedactPercentByte(Encoded, $C0 or (Cp shr 6));
    AppendRedactPercentByte(Encoded, $80 or (Cp and $3F));
  end
  else if Cp < $10000 then
  begin
    AppendRedactPercentByte(Encoded, $E0 or (Cp shr 12));
    AppendRedactPercentByte(Encoded,
      $80 or ((Cp shr 6) and $3F));
    AppendRedactPercentByte(Encoded, $80 or (Cp and $3F));
  end
  else
  begin
    AppendRedactPercentByte(Encoded, $F0 or (Cp shr 18));
    AppendRedactPercentByte(Encoded,
      $80 or ((Cp shr 12) and $3F));
    AppendRedactPercentByte(Encoded,
      $80 or ((Cp shr 6) and $3F));
    AppendRedactPercentByte(Encoded, $80 or (Cp and $3F));
  end;
end;

function PercentEncodedPathForm(const SlashPath: String): String;
var
  I, Code, NextCode: Integer;
  Encoded: String;
begin
  Encoded := '';
  I := 1;
  while I <= Length(SlashPath) do
  begin
    Code := Ord(SlashPath[I]);
    if I < Length(SlashPath) then
      NextCode := Ord(SlashPath[I + 1])
    else
      NextCode := 0;
    if (Code >= $D800) and (Code <= $DBFF) and
       (NextCode >= $DC00) and (NextCode <= $DFFF) then
    begin
      AppendRedactPercentUtf8(Encoded, $10000 + ((Code - $D800) shl 10) +
        (NextCode - $DC00));
      I := I + 2;
    end
    else if (Code > 127) or (Pos(SlashPath[I], ' %#[]^`') > 0) or
            (Code = 123) or (Code = 125) then
    begin
      AppendRedactPercentUtf8(Encoded, Code);
      I := I + 1;
    end
    else
    begin
      Encoded := Encoded + SlashPath[I];
      I := I + 1;
    end;
  end;
  Result := Encoded;
end;

{ Redact per-user paths (username) in every form they reach a log
  line: backslash, forward-slash file-URI, and percent-encoded URI.
  The manifest URI RegisterHost logs is forward-slash, so the old
  backslash-only replacement leaked the profile name into the
  sendable install-events.jsonl (ui2107). Case-insensitive via
  ReplaceCI (ui0437). }
procedure RedactOnePath(var S: String; const Path, Placeholder: String);
var Variant, PercentForm: String;
begin
  if Path = '' then exit;
  S := ReplaceCI(S, Path, Placeholder);
  Variant := Path;
  StringChange(Variant, '\', '/');
  S := ReplaceCI(S, Variant, Placeholder);
  StringChange(Variant, ' ', '%20');
  S := ReplaceCI(S, Variant, Placeholder);
  { Percent-encoded UTF-8 form: a Persian username reaches the
    sendable events file as %D8%B9... and decodes straight back. }
  PercentForm := PercentEncodedPathForm(Variant);
  if PercentForm <> Variant then
    S := ReplaceCI(S, PercentForm, Placeholder);
end;

{ Inno Setup has NO userprofile constant: ExpandConstant with that
  name raises Unknown constant at runtime (Phase B PrepareRefused
  exception, round 12). The profile folder is the USERPROFILE
  environment variable, falling back to the parent of the roaming
  AppData folder when the variable is unset. Returns '' only when
  neither source is available; callers must not build root-relative
  paths from an empty result. }
function UserProfilePath(): String;
var
  AppData: String;
begin
  Result := ExpandConstant('{%USERPROFILE}');
  if Result <> '' then exit;
  AppData := ExpandConstant('{userappdata}');
  if (Length(AppData) > 16) and
     (CompareText(Copy(AppData, Length(AppData) - 15, 16),
        '\AppData\Roaming') = 0) then
    Result := Copy(AppData, 1, Length(AppData) - 16)
  else
    Result := '';
end;

function RedactProfilePaths(const Line: String): String;
var S: String;
begin
  S := Line;
  { Longest first: helper output and custom install dirs carry the
    profile path outside LocalAppData too, and this file is sendable
    (ui0337 union with the ui2107 helper). }
  RedactOnePath(S, ExpandConstant('{localappdata}'),
    '%LOCALAPPDATA%');
  RedactOnePath(S, ExpandConstant('{userappdata}'), '%APPDATA%');
  RedactOnePath(S, UserProfilePath(), '%USERPROFILE%');
  if ExpandConstant('{%USERNAME}') <> '' then
  begin
    S := ReplaceCI(S,
      '\' + ExpandConstant('{%USERNAME}') + '\', '\%USERNAME%\');
    S := ReplaceCI(S,
      '/' + ExpandConstant('{%USERNAME}') + '/', '/%USERNAME%/');
    { Username as the final path component has no trailing slash. }
    if (Length(S) > Length(ExpandConstant('{%USERNAME}'))) and
       (CompareText(Copy(S,
         Length(S) - Length(ExpandConstant('{%USERNAME}')),
         Length(ExpandConstant('{%USERNAME}') ) + 1),
         '\' + ExpandConstant('{%USERNAME}')) = 0) then
      S := Copy(S, 1,
        Length(S) - Length(ExpandConstant('{%USERNAME}'))) +
        '%USERNAME%';
  end;
  try
    RedactOnePath(S, ExpandConstant('{app}'), '%OMNIX_APP%');
  except
  end;
  Result := S;
end;

procedure InstallBugEvent(const Line: String);
var LogDir, EventsFile, SafeLine: String; EventsSize: Int64;
  EventsRotationFailed: Boolean;
begin
  if InstallLogSuppressed then exit;
  try
    LogDir := InstallerLogDir();
    ForceDirectories(LogDir);
    EnsureBugMonitorFile(LogDir);
    { Privacy + bounds: helper command lines embed the per-user install
      path (username). The sendable events file stores the placeholder,
      never the profile path; and it rotates at 1 MB instead of growing
      for the life of the machine. Timestamps are local time and are
      labelled tsLocal — Setup has no UTC clock, so tsUtc was a lie. }
    SafeLine := RedactProfilePaths(Line);
    EventsFile := LogDir + '\install-events.jsonl';
    { FileSize64, not FileSize: in Pascal Script FileSize takes a
      var Integer size, FileSize64 (since Inno Setup 6.1) takes the
      var Int64 declared above. Passing EventsSize to FileSize is a
      type mismatch and aborted ISCC 6.7.1 at this line (PR209
      windows-smoke, line 223 col 68). }
    EventsRotationFailed := False;
    if FileExists(EventsFile) and FileSize64(EventsFile, EventsSize) and
       (EventsSize > 1048576) then
    begin
      DeleteFile(EventsFile + '.1');
      { Bounded even when rotation fails (locked .1): appending
        forever past the cap grew the sendable file without limit.
        Rotation drops history either way: count it in every
        later event so droppedEvents accounting sees the loss.
        When rename AND delete both fail (read-only/locked file)
        the append below must stop too, or the cap is a lie. }
      if not RenameFile(EventsFile, EventsFile + '.1') then
        if not DeleteFile(EventsFile) and FileExists(EventsFile) then
          EventsRotationFailed := True;
      InstallRotationCount := InstallRotationCount + 1;
    end;
    if EventsRotationFailed then exit;
    if InstallSessionId = '' then
      InstallSessionId := 'installer-' +
        GetDateTimeString('yyyymmddhhnnsszzz', '-', ':');
    InstallEventSeq := InstallEventSeq + 1;
    SaveStringToFile(EventsFile,
      '{"seq":' + IntToStr(InstallEventSeq) +
      ',"rotations":' + IntToStr(InstallRotationCount) +
      ',"sessionId":"' + InstallSessionId + '","traceId":"no-trace","tsLocal":"' +
      GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') +
      '","severity":"' + BugSeverity(Line) +
      '","category":"' + BugCategory(Line) +
      '","operation":"' + BugCategory(Line) + 'er' +
      '","status":"' + BugStatus(Line) +
      '","summary":"' + BugJsonEscape(Copy(SafeLine, 1, 240)) +
      '","durationMs":0,"host":"","officeVersion":"","message":"' +
      BugJsonEscape(SafeLine) + '"}' + #13#10, True);
  except
  end;
end;

procedure InstallLog(const Line: String);
var
  LogDir, Full: String;
  LogSize: Int64;
begin
  if InstallLogSuppressed then exit;
  try
    LogDir := InstallerLogDir();
    ForceDirectories(LogDir);
    Full := LogDir + '\install-debug.log';
    { Bounded like install-events.jsonl: every Setup run appends helper
      output here, so without rotation the sendable evidence log grew
      for the life of the machine. One 1 MB generation is kept. }
    if FileExists(Full) and FileSize64(Full, LogSize) and
       (LogSize > 1048576) then
    begin
      DeleteFile(Full + '.1');
      RenameFile(Full, Full + '.1');
    end;
    SaveStringToFile(Full, GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '  ' + BugJsonEscape(RedactProfilePaths(Line)) + #13#10, True);
  except
  end;
  InstallBugEvent(Line);
end;

{ Stage markers: written to install-debug.log like every InstallLog line.
  The ::warning:: prefix also surfaces them as GitHub Actions annotations
  when CI prints the debug log, which pinpoints the last stage reached
  before a hard Setup crash (step logs/artifacts are not always readable). }
procedure InstallStage(const Stage: String);
var LogDir: String;
begin
  if InstallLogSuppressed then exit;
  { No timestamp prefix: workflow commands only parse at line start. }
  try
    LogDir := InstallerLogDir();
    ForceDirectories(LogDir);
    SaveStringToFile(LogDir + '\install-debug.log',
      '::warning title=OMNIX setup stage::' + Stage + #13#10, True);
  except
  end;
  InstallBugEvent('STAGE: ' + Stage);
end;

procedure LogHelperOutput(const S: String; const Error, FirstLine: Boolean);
begin
  InstallLog('HELPER_OUTPUT: ' + S);
end;

{ UTF-8 base64 of a Pascal (Unicode) string, so helper arguments
  containing a Persian profile path survive the wrapper hop exactly
  (SaveStringToFile/ANSI would mangle them to '?'). }
function Utf8Base64(const S: String): String;
var
  Bytes: String;
  I, Code, NextCode: Integer;
  B1, B2, B3: Integer;
  Alphabet: String;
begin
  Bytes := '';
  I := 1;
  while I <= Length(S) do
  begin
    Code := Ord(S[I]);
    if I < Length(S) then NextCode := Ord(S[I + 1]) else NextCode := 0;
    if (Code >= $D800) and (Code <= $DBFF) and
       (NextCode >= $DC00) and (NextCode <= $DFFF) then
    begin
      Code := $10000 + ((Code - $D800) shl 10) + (NextCode - $DC00);
      I := I + 2;
    end
    else I := I + 1;
    if Code < $80 then Bytes := Bytes + Chr(Code)
    else if Code < $800 then
      Bytes := Bytes + Chr($C0 or (Code shr 6)) +
        Chr($80 or (Code and $3F))
    else if Code < $10000 then
      Bytes := Bytes + Chr($E0 or (Code shr 12)) +
        Chr($80 or ((Code shr 6) and $3F)) + Chr($80 or (Code and $3F))
    else
      Bytes := Bytes + Chr($F0 or (Code shr 18)) +
        Chr($80 or ((Code shr 12) and $3F)) +
        Chr($80 or ((Code shr 6) and $3F)) + Chr($80 or (Code and $3F));
  end;
  Alphabet := 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/';
  Result := '';
  I := 1;
  while I <= Length(Bytes) do
  begin
    B1 := Ord(Bytes[I]);
    if I + 1 <= Length(Bytes) then B2 := Ord(Bytes[I + 1]) else B2 := -1;
    if I + 2 <= Length(Bytes) then B3 := Ord(Bytes[I + 2]) else B3 := -1;
    Result := Result + Copy(Alphabet, (B1 shr 2) + 1, 1);
    if B2 < 0 then
      Result := Result + Copy(Alphabet, ((B1 and 3) shl 4) + 1, 1) + '=='
    else
    begin
      Result := Result + Copy(Alphabet,
        (((B1 and 3) shl 4) or (B2 shr 4)) + 1, 1);
      if B3 < 0 then
        Result := Result + Copy(Alphabet, ((B2 and 15) shl 2) + 1, 1) + '='
      else
        Result := Result + Copy(Alphabet,
          (((B2 and 15) shl 2) or (B3 shr 6)) + 1, 1) +
          Copy(Alphabet, (B3 and 63) + 1, 1);
    end;
    I := I + 3;
  end;
end;

{ Every Setup PowerShell helper runs hidden (a visible console the
  user can close mid-write killed helpers half-done) with a hard
  1200s timeout (a hung COM verify hung Setup forever; the longest
  legitimate helper is the VSTO trust pass: 3 hosts x its own 180s
  bound). The wrapper starts the real helper as a child, forwards
  its output/exit code, and kills the whole tree on timeout
  (exit 124). }
{ /SILENT alone does NOT suppress SuppressibleMsgBox (that needs
  /SUPPRESSMSGBOXES too): unattended installs hung on Retry/Cancel
  with Office open. Silent means silent here: return the caller's
  safe default without showing anything (ui2107). }
function OmnixMsgBox(const Text: String; const Typ: TMsgBoxType;
  const Buttons, Default: Integer): Integer;
begin
  if (IsUninstaller and UninstallSilent) or
     ((not IsUninstaller) and WizardSilent) then
    Result := Default
  else
    Result := SuppressibleMsgBox(Text, Typ, Buttons, Default);
end;

{ Bounded wait for EVERY external tool Setup launches: Inno's
  A raw unbounded wait alone let a hung tool hang Setup forever
  with no exit code and no diagnostic -- a wedged Task Scheduler
  service (schtasks), a certutil blocked on a smart-card/CSP
  prompt, tasklist/find stuck, or the Authenticode PowerShell
  stalled on a revocation network check. A thin PowerShell
  watchdog runs the real tool as its child, kills the whole tree
  after TimeoutMs and propagates the exact child exit code; 124
  marks the timeout, so every caller's existing nonzero handling
  (fail-closed probe, store read-back, residue warning) decides.
  The child inherits the stdout pipe, so output still streams to
  the log. FileName/Params ride inside single-quoted wrapper
  strings: double their single quotes, and backslash-escape
  their double quotes for the outer -Command argument (paths
  never end in a backslash before their closing quote --
  AppDirForCommandLine strips it). }
function RunBoundedTool(const FileName, Params: String;
  const TimeoutMs: Integer; var ResultCode: Integer): Boolean;
var
  EscapedFile, EscapedParams, Wrapper: String;
begin
  Result := False;
  ResultCode := -1;
  try
    EscapedFile := FileName;
    StringChangeEx(EscapedFile, '''', '''''', True);
    StringChangeEx(EscapedFile, '"', '\"', True);
    EscapedParams := Params;
    StringChangeEx(EscapedParams, '''', '''''', True);
    StringChangeEx(EscapedParams, '"', '\"', True);
    Wrapper :=
      '-ExecutionPolicy RemoteSigned -NoProfile -NonInteractive -Command "' +
      '$i=New-Object Diagnostics.ProcessStartInfo;' +
      '$i.FileName=''' + EscapedFile + ''';' +
      '$i.Arguments=''' + EscapedParams + ''';' +
      '$i.UseShellExecute=$false;' +
      '$i.CreateNoWindow=$true;' +
      '$p=[Diagnostics.Process]::Start($i);' +
      'if(-not $p.WaitForExit(' + IntToStr(TimeoutMs) + ')){' +
      'function Stop-OmnixTree([int]$RootId){try{Get-CimInstance Win32_Process -Filter (''ParentProcessId=''+$RootId) -ErrorAction Stop|ForEach-Object{Stop-OmnixTree ([int]$_.ProcessId);try{Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop}catch{}}}catch{}};' +
      'try{Stop-OmnixTree $p.Id;try{$p.Kill()}catch{}}catch{try{$p.Kill()}catch{}};' +
      'try{[void]$p.WaitForExit(10000)}catch{};' +
      'Write-Output ''TOOL_TIMEOUT: tool exceeded ' +
        IntToStr(TimeoutMs div 1000) + ' seconds and was stopped.'';' +
      'exit 124};' +
      'exit $p.ExitCode"';
    Result := ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      { Hidden: a visible console broke /VERYSILENT and could be
        closed/Ctrl+C'd mid-tool. ExecAndLogOutput still captures
        the output. }
      Wrapper, '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode, @LogHelperOutput);
  except
    InstallLog('TOOL_LAUNCH_ERROR: ' + GetExceptionMessage);
  end;
end;

function RunSetupPowerShell(const Params: String; var ResultCode: Integer): Boolean;
var Wrapper, Encoded: String;
begin
  InstallLog('HELPER_START: ' + Params);
  Result := False;
  ResultCode := -1;
  try
    Wrapper := ExpandConstant('{tmp}') + '\omnix-ps-wrapper.ps1';
    SaveStringToFile(Wrapper,
      'param([string]$Encoded)' + #13#10 +
      '$argString = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($Encoded))' + #13#10 +
      '$psi = New-Object Diagnostics.ProcessStartInfo' + #13#10 +
      '$psi.FileName = ([Environment]::SystemDirectory) + ''\WindowsPowerShell\v1.0\powershell.exe''' + #13#10 +
      '$psi.Arguments = $argString' + #13#10 +
      '$psi.UseShellExecute = $false' + #13#10 +
      '$psi.CreateNoWindow = $true' + #13#10 +
      '$psi.RedirectStandardOutput = $true' + #13#10 +
      '$psi.RedirectStandardError = $true' + #13#10 +
      '$p = [Diagnostics.Process]::Start($psi)' + #13#10 +
      '$outTask = $p.StandardOutput.ReadToEndAsync()' + #13#10 +
      '$errTask = $p.StandardError.ReadToEndAsync()' + #13#10 +
      'function Stop-OmnixTree([int]$RootId) { try { Get-CimInstance Win32_Process -Filter (''ParentProcessId='' + $RootId) -ErrorAction Stop | ForEach-Object { Stop-OmnixTree ([int]$_.ProcessId); try { Stop-Process -Id $_.ProcessId -Force -ErrorAction Stop } catch { } } } catch { } }' + #13#10 +
      'if (-not $p.WaitForExit(1200000)) { Stop-OmnixTree $p.Id; try { $p.Kill() } catch { }; try { [void]$p.WaitForExit(10000) } catch { }; Write-Output ''HELPER_TIMEOUT: helper exceeded 1200 seconds and was stopped.''; exit 124 }' + #13#10 +
      '$p.WaitForExit()' + #13#10 +
      'Write-Output $outTask.Result' + #13#10 +
      'if ($errTask.Result) { [Console]::Error.Write($errTask.Result) }' + #13#10 +
      'exit $p.ExitCode' + #13#10, False);
    Encoded := Utf8Base64('-ExecutionPolicy RemoteSigned ' + Params);
    { Hidden wrapper child: no console flash, silent or not. }
    Result := ExecAndLogOutput(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -File "' +
      Wrapper + '" -Encoded ' + Encoded, '', SW_HIDE,
      ewWaitUntilTerminated, ResultCode, @LogHelperOutput);
  except
    InstallLog('HELPER_LAUNCH_ERROR: ' + GetExceptionMessage);
  end;
  InstallLog('HELPER_EXIT: ' + IntToStr(ResultCode));
end;

function B2S(B: Boolean): String;
begin
  if B then Result := 'yes' else Result := 'no';
end;

{ Different-account elevation/run-as probe (ui2207): PrivilegesRequired=
  lowest + no overrides stops admin INSTALL MODE, but "Run as
  administrator" with another account's credentials (or run-as another
  user) still runs per-user Setup inside THAT account: localappdata,
  HKCU registration, maintenance task and uninstall entry land in the
  wrong profile and the real user's Office never sees the tab, while
  Setup reports success. Compare the Setup token user with the owner
  of explorer.exe in the same session (the interactive signed-in
  user). Block ONLY on a positive mismatch: no explorer (CI/headless),
  session 0 / SYSTEM, or a probe failure all fail open with a log
  line, so verified same-account elevated and CI installs keep
  working. Get-Process -IncludeUserName needs elevation to read
  another account's explorer -- exactly the elevated-different-account
  case; a non-elevated run-as-other-user can still evade the probe
  and remains a documented residual. }
function RunningAsDifferentAccount(): Boolean;
var ResultCode: Integer;
begin
  Result := False;
  { Only an elevated token can read another account's explorer owner,
    so the probe can only ever fire when IsAdmin; skip the PowerShell
    startup cost (and failure surface) for normal per-user runs. }
  if not IsAdmin then exit;
  RunSetupPowerShell('-NoProfile -NonInteractive -Command "try { ' +
    '$me=[Security.Principal.WindowsIdentity]::GetCurrent().Name; ' +
    '$sid=(Get-Process -Id $PID).SessionId; ' +
    'if ($sid -eq 0 -or $me -match ''SYSTEM$'') { exit 0 }; ' +
    '$exp=Get-Process explorer -IncludeUserName -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq $sid } | Select-Object -First 1; ' +
    'if (-not $exp -or -not $exp.UserName) { exit 0 }; ' +
    'if ($exp.UserName -ieq $me) { exit 0 }; ' +
    'Write-Output ''SESSION_USER_MISMATCH''; exit 3 } catch { exit 0 }"',
    ResultCode);
  Result := (ResultCode = 3);
  InstallLog('Session account probe: differentAccount=' + B2S(Result) +
    ' probeExit=' + IntToStr(ResultCode));
end;

{ Explicit opt-in setup switches (/ALLOWVSTODOWNLOAD, /ALLOWDOWNGRADE):
  consent that a silent run cannot give through a dialog must be
  spelled out on the command line, never assumed. }
function HasSetupParam(const Name: String): Boolean;
var
  I: Integer;
  P: String;
  Grant, BoundaryForm: Boolean;
begin
  Result := False;
  for I := 1 to ParamCount do
  begin
    P := Uppercase(ParamStr(I));
    { ColonForm: deployment scripts also spell the switch
      /NAME:0 or /NAME:1; normalize the colon of THIS switch
      to '=' so the exact matches below see both spellings. }
    if Pos('/' + Name + ':', P) = 1 then
      { Copy-concat, not P[...] := '=': string index assignment is
        unproven in Inno Pascal Script (only occurrence was here). }
      P := Copy(P, 1, Length(Name) + 1) + '=' +
        Copy(P, Length(Name) + 3, Length(P));
    { Only a bare switch or an explicit true value is consent:
      /ALLOW...=0, =false or =no is a deployment script WITHHOLDING
      consent and must never authorize the download/downgrade.
      An explicit false ANYWHERE wins: a wrapper appending =0
      to override baked-in default args was ignored when a
      bare granting switch appeared earlier on the line. }
    if (P = '/' + Name + '=0') or (P = '/' + Name + '=FALSE') or
       (P = '/' + Name + '=NO') or (P = '/' + Name + '=OFF') or
       (P = '/' + Name + '=N') or
       (P = '/' + Name + '=DISABLED') or
       (P = '/' + Name + '=F') or (P = '/' + Name + '=DENY') or
       (P = '/' + Name + '=NEVER') or
       (P = '/' + Name + '=NONE') then
    begin
      Result := False;
      exit;
    end;
    Grant := (P = '/' + Name) or (P = '/' + Name + '=1') or
       (P = '/' + Name + '=TRUE') or (P = '/' + Name + '=YES') or
       (P = '/' + Name + '=ON') or (P = '/' + Name + '=Y') or
       (P = '/' + Name + '=ENABLED');
    if Grant then
      Result := True
    else
    begin
      { Fail closed on every other spelling of THIS switch:
        cancellation was a denylist, so an unrecognized
        withhold value (/NAME=2, /NAME=maybe, /NAME=) after a
        bare granting switch left the grant standing. Any
        /NAME<boundary> form that is not an explicit grant
        withholds consent; a longer switch name
        (/NAME2, /NAMEXYZ) is a different switch and the
        alphanumeric boundary check keeps it out. }
      BoundaryForm := (Pos('/' + Name, P) = 1) and
        (Length(P) > Length(Name) + 1) and
        not ((P[Length(Name) + 2] >= 'A') and
             (P[Length(Name) + 2] <= 'Z')) and
        not ((P[Length(Name) + 2] >= '0') and
             (P[Length(Name) + 2] <= '9'));
      if BoundaryForm then
      begin
        Result := False;
        exit;
      end;
    end;
  end;
end;

{ Numeric dotted-version compare for the downgrade gate: '0.2' and
  '0.2-smoke' are the same version, '0.10' is newer than '0.2'.
  Non-numeric suffixes carry no ordering and are ignored. }
function VersionPart(const S: String; const Part: Integer): Integer;
var
  I, Seen, Value, Digit: Integer;
  InNumber, WasInNumber: Boolean;
begin
  Result := 0;
  Seen := 0;
  Value := 0;
  InNumber := False;
  for I := 1 to Length(S) do
  begin
    { Localized digits a DisplayVersion can carry (fullwidth,
      Arabic-Indic, Persian): ASCII-only matching read such a
      version as 0.0, so the downgrade gate never fired. }
    Digit := -1;
    if (S[I] >= '0') and (S[I] <= '9') then
      Digit := Ord(S[I]) - Ord('0')
    else if (Ord(S[I]) >= $FF10) and (Ord(S[I]) <= $FF19) then
      Digit := Ord(S[I]) - $FF10
    else if (Ord(S[I]) >= $0660) and (Ord(S[I]) <= $0669) then
      Digit := Ord(S[I]) - $0660
    else if (Ord(S[I]) >= $06F0) and (Ord(S[I]) <= $06F9) then
      Digit := Ord(S[I]) - $06F0
    else if (Ord(S[I]) >= $0966) and (Ord(S[I]) <= $096F) then
      Digit := Ord(S[I]) - $0966
    else if (Ord(S[I]) >= $09E6) and (Ord(S[I]) <= $09EF) then
      Digit := Ord(S[I]) - $09E6
    else if (Ord(S[I]) >= $0E50) and (Ord(S[I]) <= $0E59) then
      Digit := Ord(S[I]) - $0E50
    else if (Ord(S[I]) >= $0BE6) and (Ord(S[I]) <= $0BEF) then
      Digit := Ord(S[I]) - $0BE6
    else if (Ord(S[I]) >= $0D66) and (Ord(S[I]) <= $0D6F) then
      Digit := Ord(S[I]) - $0D66
    else if (Ord(S[I]) >= $1040) and (Ord(S[I]) <= $1049) then
      Digit := Ord(S[I]) - $1040
    else if (Ord(S[I]) >= $17E0) and (Ord(S[I]) <= $17E9) then
      Digit := Ord(S[I]) - $17E0
    else if (Ord(S[I]) >= $0F20) and (Ord(S[I]) <= $0F29) then
      Digit := Ord(S[I]) - $0F20
    else if (Ord(S[I]) >= $0AE6) and (Ord(S[I]) <= $0AEF) then
      Digit := Ord(S[I]) - $0AE6
    else if (Ord(S[I]) >= $0A66) and (Ord(S[I]) <= $0A6F) then
      Digit := Ord(S[I]) - $0A66
    else if (Ord(S[I]) >= $0B66) and (Ord(S[I]) <= $0B6F) then
      Digit := Ord(S[I]) - $0B66
    else if (Ord(S[I]) >= $0C66) and (Ord(S[I]) <= $0C6F) then
      Digit := Ord(S[I]) - $0C66
    else if (Ord(S[I]) >= $0CE6) and (Ord(S[I]) <= $0CEF) then
      Digit := Ord(S[I]) - $0CE6
    else if (Ord(S[I]) >= $0ED0) and (Ord(S[I]) <= $0ED9) then
      Digit := Ord(S[I]) - $0ED0;
    if Digit >= 0 then
    begin
      if not InNumber then
      begin
        InNumber := True;
        Seen := Seen + 1;
        Value := 0;
      end;
      if Seen = Part then
      begin
        { Saturate accumulation: a tampered/huge DisplayVersion
          digit run overflowed the 32-bit Integer and could wrap
          below the Setup version, defeating the downgrade gate.
          Saturating (not just capping growth) keeps ordering:
          the old cap parsed 1000000000 below 999999999. }
        if Value > 99999999 then
          Value := 999999999
        else
          Value := Value * 10 + Digit;
      end;
    end
    else
    begin
      if InNumber and (Seen = Part) then
      begin
        Result := Value;
        exit;
      end;
      WasInNumber := InNumber;
      InNumber := False;
      { '-' starts a prerelease suffix and '+' build metadata:
        digits after either ("0.2-rc1", "0.2+hotfix1") carry no
        version ordering. Counting the build digits as a part
        made "0.2+hotfix1" newer than "0.2", so the downgrade
        gate could block a same-version repair. Same for a
        suffix with no separator ("0.2rc1") and a parenthetical
        ("0.2 (64-bit)"): their digits are not version parts.
        A leading letter ("v0.2") is before any part and the
        digits after it still count. }
      { Only '.' separates version parts (the Arabic and
        fullwidth decimal dots count as '.'): every other
        punctuation after the first part terminates the core.
        The old letter/'('/'-'/'+' list let "0.2 [64-bit]",
        "0.2_1" and "0.2,1" grow a phantom third part, so the
        downgrade gate blocked a same-version repair. An
        empty part ("0..3") terminates too instead of
        collapsing to 0.3. }
      if (S[I] = '-') or (S[I] = '+') then exit;
      if Seen >= 1 then
      begin
        if (S[I] = '.') or (Ord(S[I]) = $066B) or
           (Ord(S[I]) = $FF0E) then
        begin
          if not WasInNumber then exit;
        end
        else
          exit;
      end;
    end;
  end;
  if InNumber and (Seen = Part) then Result := Value;
end;

{ One version part as a normalized digit string (localized
  digits mapped to ASCII, leading zeros stripped), with the
  same scan rules as VersionPart. Integer saturation made
  every part above 999999999 compare equal, so an installed
  1000000000.0 read as the setup 999999999.0 and the
  downgrade gate never fired; digit strings order by
  length, then lexicographically, at any magnitude. }
function VersionPartText(const S: String;
  const Part: Integer): String;
var
  I, Seen, Digit, ZeroScan: Integer;
  InNumber, WasInNumber: Boolean;
  Value: String;
begin
  Result := '0';
  Seen := 0;
  Value := '';
  InNumber := False;
  for I := 1 to Length(S) do
  begin
    Digit := -1;
    if (S[I] >= '0') and (S[I] <= '9') then
      Digit := Ord(S[I]) - Ord('0')
    else if (Ord(S[I]) >= $FF10) and (Ord(S[I]) <= $FF19) then
      Digit := Ord(S[I]) - $FF10
    else if (Ord(S[I]) >= $0660) and (Ord(S[I]) <= $0669) then
      Digit := Ord(S[I]) - $0660
    else if (Ord(S[I]) >= $06F0) and (Ord(S[I]) <= $06F9) then
      Digit := Ord(S[I]) - $06F0
    else if (Ord(S[I]) >= $0966) and (Ord(S[I]) <= $096F) then
      Digit := Ord(S[I]) - $0966
    else if (Ord(S[I]) >= $09E6) and (Ord(S[I]) <= $09EF) then
      Digit := Ord(S[I]) - $09E6
    else if (Ord(S[I]) >= $0E50) and (Ord(S[I]) <= $0E59) then
      Digit := Ord(S[I]) - $0E50
    else if (Ord(S[I]) >= $0BE6) and (Ord(S[I]) <= $0BEF) then
      Digit := Ord(S[I]) - $0BE6
    else if (Ord(S[I]) >= $0D66) and (Ord(S[I]) <= $0D6F) then
      Digit := Ord(S[I]) - $0D66
    else if (Ord(S[I]) >= $1040) and (Ord(S[I]) <= $1049) then
      Digit := Ord(S[I]) - $1040
    else if (Ord(S[I]) >= $17E0) and (Ord(S[I]) <= $17E9) then
      Digit := Ord(S[I]) - $17E0
    else if (Ord(S[I]) >= $0F20) and (Ord(S[I]) <= $0F29) then
      Digit := Ord(S[I]) - $0F20
    else if (Ord(S[I]) >= $0AE6) and (Ord(S[I]) <= $0AEF) then
      Digit := Ord(S[I]) - $0AE6
    else if (Ord(S[I]) >= $0A66) and (Ord(S[I]) <= $0A6F) then
      Digit := Ord(S[I]) - $0A66
    else if (Ord(S[I]) >= $0B66) and (Ord(S[I]) <= $0B6F) then
      Digit := Ord(S[I]) - $0B66
    else if (Ord(S[I]) >= $0C66) and (Ord(S[I]) <= $0C6F) then
      Digit := Ord(S[I]) - $0C66
    else if (Ord(S[I]) >= $0CE6) and (Ord(S[I]) <= $0CEF) then
      Digit := Ord(S[I]) - $0CE6
    else if (Ord(S[I]) >= $0ED0) and (Ord(S[I]) <= $0ED9) then
      Digit := Ord(S[I]) - $0ED0;
    if Digit >= 0 then
    begin
      if not InNumber then
      begin
        InNumber := True;
        Seen := Seen + 1;
        Value := '';
      end;
      if Seen = Part then
        Value := Value + Copy('0123456789', Digit + 1, 1);
    end
    else
    begin
      if InNumber and (Seen = Part) then
      begin
        { Index scan, not copy-per-zero: a planted long
          DisplayVersion of zeros made this quadratic. }
        ZeroScan := 1;
        while (ZeroScan < Length(Value)) and
              (Value[ZeroScan] = '0') do
          ZeroScan := ZeroScan + 1;
        if ZeroScan > 1 then
          Value := Copy(Value, ZeroScan,
            Length(Value) - ZeroScan + 1);
        if Value <> '' then Result := Value;
        exit;
      end;
      WasInNumber := InNumber;
      InNumber := False;
      if (S[I] = '-') or (S[I] = '+') then exit;
      { Anchor: letters before the first digit are not a
        version ('Build 2026.1' parsed as 2026.1 and
        falsely blocked a same-version repair). Only a
        leading v/V and spaces may precede the digits. }
      if (Seen = 0) and (S[I] <> ' ') and (S[I] <> 'v') and
         (S[I] <> 'V') then exit;
      if Seen >= 1 then
      begin
        if (S[I] = '.') or (Ord(S[I]) = $066B) or
           (Ord(S[I]) = $FF0E) then
        begin
          if not WasInNumber then exit;
        end
        else
          exit;
      end;
    end;
  end;
  if InNumber and (Seen = Part) then
  begin
    { Index scan, not copy-per-zero: a planted long
      DisplayVersion of zeros made this quadratic. }
    ZeroScan := 1;
    while (ZeroScan < Length(Value)) and
          (Value[ZeroScan] = '0') do
      ZeroScan := ZeroScan + 1;
    if ZeroScan > 1 then
      Value := Copy(Value, ZeroScan,
        Length(Value) - ZeroScan + 1);
    if Value <> '' then Result := Value;
  end;
end;

function CompareVersionText(const A, B: String): Integer;
var
  Part, I: Integer;
  TA, TB: String;
begin
  Result := 0;
  { Every part orders, not just the first four: an
    installed 0.2.0.0.1 read equal to setup 0.2 and the
    downgrade gate never fired. Equal-length digit
    strings compare digit by digit. 64 parts: the old
    16-part cap read a 17-part installed version equal
    to setup the same way. }
  for Part := 1 to 64 do
  begin
    TA := VersionPartText(A, Part);
    TB := VersionPartText(B, Part);
    if Length(TA) > Length(TB) then
    begin Result := 1; exit; end;
    if Length(TA) < Length(TB) then
    begin Result := -1; exit; end;
    for I := 1 to Length(TA) do
    begin
      if Ord(TA[I]) > Ord(TB[I]) then
      begin Result := 1; exit; end;
      if Ord(TA[I]) < Ord(TB[I]) then
      begin Result := -1; exit; end;
    end;
  end;
end;

{ Uninstall failures must not vanish into the log folder uninstall then
  deletes. Every uninstall warning is counted and accumulated here; the
  final verification in usPostUninstall reports them (dialog + a residue
  report on the Desktop) instead of a silent false-complete success. }
procedure UninstallWarn(const Line: String);
begin
  UninstallWarningCount := UninstallWarningCount + 1;
  UninstallWarningText := UninstallWarningText + '- ' + Line + #13#10;
  InstallLog(Line);
end;

{ Delete a registry key and read back: a delete that silently failed
  (ACL, locked hive) must surface as an uninstall warning, never as a
  false 'removed' log line. }
procedure DeleteRegKeyVerified(const Key: String);
begin
  if not RegKeyExists(HKCU, Key) then exit;
  RegDeleteKeyIncludingSubkeys(HKCU, Key);
  if RegKeyExists(HKCU, Key) then
    UninstallWarn('REGISTRY_WARNING: key could not be removed: HKCU\' + Key);
end;

function HostExeName(const Host: String): String;
begin
  if CompareText(Host, 'Excel') = 0 then Result := 'EXCEL.EXE'
  else if CompareText(Host, 'Word') = 0 then Result := 'WINWORD.EXE'
  else if CompareText(Host, 'PowerPoint') = 0 then Result := 'POWERPNT.EXE'
  else Result := '';
end;

function HostsSummary(): String;
var I: Integer;
begin
  Result := '';
  if HostList = nil then exit;
  for I := 0 to HostList.Count - 1 do
  begin
    if I > 0 then Result := Result + ', ';
    Result := Result + HostList[I];
  end;
end;

{ --- Pre-managed evidence -------------------------------------------------
  One structured snapshot Setup writes even when managed OMNIX code never
  loads (tab missing, VSTO trust pending, registration wrong): outcome,
  detected Windows/Office, helper exit codes and the per-host canonical
  registration read-back (LoadBehavior + manifest kind/file name only —
  never the user-profile path). Written at ssInstall (in_progress, so a
  hard Setup crash still leaves evidence), at ssPostInstall (final
  outcome), on elevation/compat blocks and on uninstall. The add-in
  imports it into omnix-bugs.json; OMNIX-Diagnose.bat prints it. }
function EvidenceBool(B: Boolean): String;
begin
  if B then Result := 'true' else Result := 'false';
end;

function RegistrationEvidence(const Host: String): String;
var
  Key, Manifest, Kind, ManifestBase, LoadJson: String;
  LoadBehavior: Cardinal;
  HasLoad: Boolean;
  I, BaseStart: Integer;
begin
  Key := Format(CanonicalRegAddinsFmt, [Host]);
  Manifest := '';
  LoadBehavior := 0;
  HasLoad := RegQueryDWordValue(HKCU, Key, 'LoadBehavior', LoadBehavior);
  if not RegQueryStringValue(HKCU, Key, 'Manifest', Manifest) then Manifest := '';
  if Manifest = '' then Kind := 'missing'
  else if Pos('|vstolocal', Lowercase(Manifest)) > 0 then Kind := 'vstolocal'
  else Kind := 'other';
  { Evidence must not invent state when the add-in never loads: a
    missing/wrong-type LoadBehavior is null (not 0, which is a real
    Microsoft value meaning do-not-load), and manifestFile is the
    actual basename found (never the profile path), not the expected
    name asserted regardless of what registration really points at. }
  if HasLoad then LoadJson := IntToStr(LoadBehavior) else LoadJson := 'null';
  ManifestBase := Trim(Manifest);
  if Pos('|', ManifestBase) > 0 then
    ManifestBase := Copy(ManifestBase, 1, Pos('|', ManifestBase) - 1);
  BaseStart := 1;
  for I := 1 to Length(ManifestBase) do
    if (ManifestBase[I] = '\') or (ManifestBase[I] = '/') then
      BaseStart := I + 1;
  ManifestBase := Copy(ManifestBase, BaseStart, Length(ManifestBase));
  Result := '"' + Host + '":{"registered":' +
    EvidenceBool(HasLoad or (Manifest <> '')) +
    ',"loadBehavior":' + LoadJson +
    ',"manifestKind":"' + Kind + '"' +
    ',"manifestFile":"' + BugJsonEscape(ManifestBase) + '"' +
    ',"manifestMatchesHost":' +
    EvidenceBool(Pos('OMNIX.' + Uppercase(Host) + '.VSTO', Uppercase(Manifest)) > 0) + '}';
end;

procedure WritePreManagedEvidence(const Outcome: String;
  const DeploymentOk, RegistrationOk, MaintenanceOk: Boolean;
  const TrustExit, VerifyExit: Integer);
var LogDir, HostsJson, Json: String; I: Integer;
begin
  if InstallLogSuppressed then exit;
  try
    LogDir := InstallerLogDir();
    ForceDirectories(LogDir);
    HostsJson := '';
    if HostList <> nil then
      for I := 0 to HostList.Count - 1 do
      begin
        if I > 0 then HostsJson := HostsJson + ',';
        HostsJson := HostsJson + '"' + BugJsonEscape(HostList[I]) + '"';
      end;
    Json :=
      '{' + #13#10 +
      '  "schema": 1,' + #13#10 +
      '  "kind": "omnix-pre-managed-evidence",' + #13#10 +
      '  "app": "OMNIX",' + #13#10 +
      '  "appVersion": "v{#MyAppVersionText}",' + #13#10 +
      '  "variant": "' + Copy('{#VariantSuffix}', 2, 20) + '",' + #13#10 +
      '  "generatedLocal": "' + GetDateTimeString('yyyy-mm-dd hh:nn:ss.zzz', '-', ':') + '",' + #13#10 +
      '  "outcome": "' + BugJsonEscape(Outcome) + '",' + #13#10 +
      '  "windowsBuild": ' + IntToStr(WindowsBuildDetected) + ',' + #13#10 +
      '  "highestOfficeMajor": ' + IntToStr(HighestOfficeMajor) + ',' + #13#10 +
      '  "olderOfficeDetected": ' + EvidenceBool(OlderOfficeDetected) + ',' + #13#10 +
      '  "hosts": [' + HostsJson + '],' + #13#10 +
      '  "deploymentOk": ' + EvidenceBool(DeploymentOk) + ',' + #13#10 +
      '  "registrationOk": ' + EvidenceBool(RegistrationOk) + ',' + #13#10 +
      '  "maintenanceOk": ' + EvidenceBool(MaintenanceOk) + ',' + #13#10 +
      '  "maintenanceTaskInstalled": ' + EvidenceBool(MaintenanceTaskInstalled) + ',' + #13#10 +
      '  "trustPending": ' + EvidenceBool(InstallTrustPending) + ',' + #13#10 +
      '  "restartNeeded": ' + EvidenceBool(VstoRestartNeeded) + ',' + #13#10 +
      '  "trustExitCode": ' + IntToStr(TrustExit) + ',' + #13#10 +
      '  "verifyExitCode": ' + IntToStr(VerifyExit) + ',' + #13#10 +
      '  "registration": {' +
        RegistrationEvidence('Excel') + ',' +
        RegistrationEvidence('Word') + ',' +
        RegistrationEvidence('PowerPoint') + '},' + #13#10 +
      '  "noteEn": "Written by Setup before/without managed OMNIX code loading. Send omnix-bugs.json complete; it imports this evidence.",' + #13#10 +
      { noteFa is JSON \u-escaped on purpose: SaveStringToFile takes an
        AnsiString, so a literal Persian string would be mangled to '?'
        on any Windows whose ANSI codepage is not Persian. The escaped
        form is pure ASCII in the file and every JSON reader decodes it
        back to the Persian sentence. }
      '  "noteFa": "\u0627\u06cc\u0646 \u0633\u0646\u062f \u0631\u0627 \u0646\u0635\u0628\u200c\u06a9\u0646\u0646\u062f\u0647 \u067e\u06cc\u0634 \u0627\u0632 \u0628\u0627\u0631\u06af\u0630\u0627\u0631\u06cc \u06a9\u062f OMNIX \u0646\u0648\u0634\u062a\u0647 \u0627\u0633\u062a\u061b \u0641\u0627\u06cc\u0644 omnix-bugs.json \u0631\u0627 \u06a9\u0627\u0645\u0644 \u0628\u0641\u0631\u0633\u062a\u06cc\u062f."' + #13#10 +
      '}' + #13#10;
    SaveStringToFile(LogDir + '\pre-managed-evidence.json', Json, False);
  except
  end;
end;

procedure ProcessProbeOutput(const S: String; const Error, FirstLine: Boolean);
begin
  { tasklist reports a clean no-match as an INFO line, and on some
    Windows builds that line arrives on stderr: counting every
    stderr line as a probe error read every absent host as running
    and silent installs aborted in PrepareToInstall (exit 7) even
    with the direct-exec probe. The INFO no-match line is the
    not-running answer, never an error. }
  if Pos('NO TASKS ARE RUNNING', Uppercase(S)) > 0 then
    ProbeNoMatch := True
  else if Error then ProbeSawError := True;
  if Pos(Uppercase(ProbeImageName), Uppercase(S)) > 0 then ProbeFound := True;
end;

function IsProcessRunning(const ImageName: String): Boolean;
var ResultCode: Integer; SessionName, SessionFilter: String;
begin
  ResultCode := -1;
  ProbeImageName := ImageName;
  ProbeFound := False;
  ProbeSawError := False;
  ProbeNoMatch := False;
  { Fail closed: if the probe itself cannot run, assume the host may be
    running rather than uninstalling/installing under a live Office.
    The old tasklist-piped-to-find shape failed OPEN: a tasklist error
    (access denied, WMI/service failure) made find exit 1, exactly like
    "not running", so Setup proceeded under a possibly live Office.
    Reading the probe output directly separates the three outcomes:
    image line found = running; clean exit with no match = not running;
    error output or a nonzero exit without a match = unknown = running.
    Fully qualified system tool, executed directly with no cmd
    wrapper: unqualified tasklist searches the launch current
    directory first, so a planted tasklist.exe beside the
    downloaded Setup would run in the Setup context. The old
    cmd-wrapper form also broke the probe outright: cmd strips
    the first and last quote of a multi-quote command line, so
    the IMAGENAME filter reached tasklist mangled, tasklist
    errored, and the fail-closed union read every host as
    running -- silent installs aborted in PrepareToInstall
    (exit 7) on machines with no Office process at all. }
  { Scope to this logon session: Office in another RDP/fast-user
    session cannot lock this user's install files. No session
    name (service context) keeps the unscoped probe. }
  SessionName := ExpandConstant('{%SESSIONNAME}');
  SessionFilter := '';
  if (SessionName <> '') and (Pos('"', SessionName) = 0) then
    SessionFilter := ' /FI "SESSIONNAME eq ' + SessionName + '"';
  if not ExecAndLogOutput(ExpandConstant('{sys}\tasklist.exe'),
       '/FI "IMAGENAME eq ' + ImageName + '"' + SessionFilter + ' /NH',
       '', SW_HIDE, ewWaitUntilTerminated, ResultCode, @ProcessProbeOutput) then
  begin
    InstallLog('OFFICE_PROBE: ' + ImageName +
      ' probe could not start; treated as running (fail closed)');
    Result := True;
    exit;
  end;
  { A real error line always fails closed, even beside an INFO
    no-match line (a probe that printed INFO then errored or was
    cut short is unknown, never absent). The INFO exemption
    covers only the exit code tasklist pairs with its no-match
    answer on builds that report it on stderr. }
  Result := ProbeFound or ProbeSawError or
    ((ResultCode <> 0) and not ProbeNoMatch);
  InstallLog('OFFICE_PROBE: ' + ImageName + ' found=' + B2S(ProbeFound) +
    ' noMatch=' + B2S(ProbeNoMatch) + ' sawError=' + B2S(ProbeSawError) +
    ' exit=' + IntToStr(ResultCode) + ' running=' + B2S(Result));
end;

{ --- Compatibility gate: Windows 10/11 + Office 2013+ (hard), older
      Office side-by-side only warns. Decision logic lives in
      runtime-policy.iss (CompatGateDecision) and is mirrored in C#
      (CompatibilityGate). A host counts as supported only with positive
      version evidence >= 15; an App Paths entry pointing at Office14
      (or an unknown custom folder) never registers. --- }

// A relative registry path would resolve against Setup's current
// directory: nondeterministic host evidence, and the maintenance scan
// (logon, unrelated current directory) could never reproduce it. Only
// a rooted drive or UNC path counts as Office evidence.
function IsRootedWinPath(const P: String): Boolean;
begin
  Result := ((Length(P) >= 3) and (Copy(P, 2, 1) = ':') and
             ((Copy(P, 3, 1) = '\') or (Copy(P, 3, 1) = '/'))) or
            (Copy(P, 1, 2) = '\\') or (Copy(P, 1, 2) = '//');
end;

{ Registry path evidence may be REG_EXPAND_SZ (%ProgramFiles%\...).
  RegQueryStringValue returns it unexpanded, so without this the
  installer missed a custom-folder Office that the maintenance script
  (which expands) detects -- the two detectors must agree. Undefined
  variables stay literal and then fail the rooted-path check. }
function ExpandEnvVars(const S: String): String;
var
  I, Start: Integer;
  Name, Value: String;
begin
  Result := '';
  I := 1;
  while I <= Length(S) do
  begin
    if S[I] = '%' then
    begin
      Start := I;
      I := I + 1;
      while (I <= Length(S)) and (S[I] <> '%') do I := I + 1;
      if I <= Length(S) then
      begin
        Name := Copy(S, Start + 1, I - Start - 1);
        Value := GetEnv(Name);
        if Value <> '' then Result := Result + Value
        else Result := Result + Copy(S, Start, I - Start + 1);
        I := I + 1;
      end
      else
        Result := Result + Copy(S, Start, Length(S) - Start + 1);
    end
    else
    begin
      Result := Result + S[I];
      I := I + 1;
    end;
  end;
end;

procedure NoteOfficeEvidence(const Major: Integer; var SupportedMajor, OlderMajor: Integer);
begin
  if Major >= 15 then
  begin
    if Major > SupportedMajor then SupportedMajor := Major;
  end
  else if Major > 0 then
  begin
    if Major > OlderMajor then OlderMajor := Major;
  end;
end;

{ EVERY App Paths candidate is evidence, matching the maintenance
  scan: taking only the first existing candidate let a stale
  Office14 HKLM entry mask a supported Office16 HKCU entry, so
  Setup refused a host the logon task would have registered.
  Returns True when at least one candidate exe exists in a custom
  folder (major 0), which Click-to-Run data may then version. }
function NoteAppPathEvidence(const Exe: String;
  var SupportedMajor, OlderMajor: Integer): Boolean;
var
  P: String;
  Views: array[0..2] of Integer;
  I, Major: Integer;
begin
  Result := False;
  Views[0] := HKLM64; Views[1] := HKLM32; Views[2] := HKCU;
  for I := 0 to 2 do
  begin
    if (I = 0) and (not IsWin64) then continue;
    if RegQueryStringValue(Views[I],
         'SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\' + Exe,
         '', P) then
      begin
        P := ExpandEnvVars(RemoveQuotes(P));
        if IsRootedWinPath(P) and FileExists(P) then
        begin
          Major := OfficeMajorFromPath(P);
          NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
          if Major = 0 then Result := True;
        end;
      end;
  end;
end;

procedure CheckOfficeFolder(const Root, Folder, Exe: String; const Major: Integer;
  var SupportedMajor, OlderMajor: Integer);
begin
  if FileExists(Root + '\Microsoft Office\' + Folder + '\' + Exe) then
    NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
end;

{ Collects version evidence for one host from App Paths, the standard
  OfficeNN folders (supported and older), MSI InstallRoot keys and, for a
  host executable in a custom folder, Click-to-Run VersionToReport. }
procedure DetectHostOffice(const Host: String; var SupportedMajor, OlderMajor: Integer);
var
  Exe, P, Ver, Leaf: String;
  I, J, Major: Integer;
  CustomFolderExe: Boolean;
begin
  SupportedMajor := 0;
  OlderMajor := 0;
  Exe := HostExeName(Host);
  if Exe = '' then exit;

  CustomFolderExe := NoteAppPathEvidence(Exe, SupportedMajor, OlderMajor);

  CheckOfficeFolder(ExpandConstant('{pf32}'), 'root\Office16', Exe, 16, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office16', Exe, 16, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'root\Office15', Exe, 15, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office15', Exe, 15, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office14', Exe, 14, SupportedMajor, OlderMajor);
  CheckOfficeFolder(ExpandConstant('{pf32}'), 'Office12', Exe, 12, SupportedMajor, OlderMajor);
  if IsWin64 then
  begin
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'root\Office16', Exe, 16, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office16', Exe, 16, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'root\Office15', Exe, 15, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office15', Exe, 15, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office14', Exe, 14, SupportedMajor, OlderMajor);
    CheckOfficeFolder(ExpandConstant('{pf64}'), 'Office12', Exe, 12, SupportedMajor, OlderMajor);
  end;

  { MSI installs in custom folders: versioned InstallRoot + host exe.
    Common AND per-host InstallRoot, HKLM (both views) AND HKCU --
    exactly the maintenance scan's evidence set. Reading only HKLM
    Common here made Setup refuse "no Office" for a per-user MSI
    install the logon scan would happily have registered. }
  for I := 0 to 3 do
  begin
    if I = 0 then begin Ver := '16.0'; Major := 16; end
    else if I = 1 then begin Ver := '15.0'; Major := 15; end
    else if I = 2 then begin Ver := '14.0'; Major := 14; end
    else begin Ver := '12.0'; Major := 12; end;
    { Common AND per-host InstallRoot, HKLM both views AND HKCU:
      the maintenance scan already read all of these, so a custom
      MSI install recorded only per-host/HKCU was registered by
      the logon task but refused by Setup (detection divergence). }
    for J := 0 to 1 do
    begin
      if J = 0 then Leaf := 'Common' else Leaf := Host;
      if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Office\' + Ver + '\' + Leaf + '\InstallRoot', 'Path', P) then
      begin
        P := ExpandEnvVars(RemoveQuotes(P));
        if IsRootedWinPath(P) and FileExists(AddBackslash(P) + Exe) then
          NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
      end;
      if IsWin64 then
        if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Office\' + Ver + '\' + Leaf + '\InstallRoot', 'Path', P) then
        begin
          P := ExpandEnvVars(RemoveQuotes(P));
          if IsRootedWinPath(P) and FileExists(AddBackslash(P) + Exe) then
            NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
        end;
      if RegQueryStringValue(HKCU, 'Software\Microsoft\Office\' + Ver + '\' + Leaf + '\InstallRoot', 'Path', P) then
      begin
        P := ExpandEnvVars(RemoveQuotes(P));
        if IsRootedWinPath(P) and FileExists(AddBackslash(P) + Exe) then
          NoteOfficeEvidence(Major, SupportedMajor, OlderMajor);
      end;
    end;
  end;

  { Click-to-Run: only to version a host exe whose folder gave no evidence. }
  if CustomFolderExe and (SupportedMajor = 0) then
  begin
    { VersionToReport and ClientVersionToReport, both views --
      exactly the names the maintenance scan accepts. }
    for J := 0 to 1 do
    begin
      if J = 0 then Leaf := 'VersionToReport'
      else Leaf := 'ClientVersionToReport';
      if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', Leaf, P) then
        NoteOfficeEvidence(OfficeMajorFromVersion(P), SupportedMajor, OlderMajor);
      if (SupportedMajor = 0) and IsWin64 then
        if RegQueryStringValue(HKLM64, 'SOFTWARE\Microsoft\Office\ClickToRun\Configuration', Leaf, P) then
          NoteOfficeEvidence(OfficeMajorFromVersion(P), SupportedMajor, OlderMajor);
      if SupportedMajor > 0 then break;
    end;
  end;
end;

{ Supported = positive Office 2013+ evidence for this host. }
function IsHostInstalled(const Host: String): Boolean;
var SupportedMajor, OlderMajor: Integer;
begin
  DetectHostOffice(Host, SupportedMajor, OlderMajor);
  Result := SupportedMajor >= 15;
end;

function OlderHostsSummary(): String;
var I: Integer;
begin
  Result := '';
  if OlderHostList = nil then exit;
  for I := 0 to OlderHostList.Count - 1 do
  begin
    if I > 0 then Result := Result + ', ';
    Result := Result + OlderHostList[I];
  end;
end;

function DetectWindowsBuild(): Integer;
var
  Version: TWindowsVersion;
  P: String;
begin
  GetWindowsVersionEx(Version);
  Result := Version.Build;
  if Result = 0 then
    if RegQueryStringValue(HKLM32, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion', 'CurrentBuildNumber', P) then
      Result := StrToIntDef(P, 0);
end;

procedure DetectHosts();
var
  I, SupportedMajor, OlderMajor: Integer;
  Host: String;
begin
  if HostList <> nil then HostList.Free;
  HostList := TStringList.Create;
  if OlderHostList <> nil then OlderHostList.Free;
  OlderHostList := TStringList.Create;
  HighestOfficeMajor := 0;
  OlderOfficeDetected := False;
  WindowsBuildDetected := DetectWindowsBuild();
  for I := 0 to 2 do
  begin
    if I = 0 then Host := 'Excel' else if I = 1 then Host := 'Word' else Host := 'PowerPoint';
    DetectHostOffice(Host, SupportedMajor, OlderMajor);
    if SupportedMajor >= 15 then HostList.Add(Host);
    if OlderMajor > 0 then
    begin
      OlderHostList.Add(Host);
      OlderOfficeDetected := True;
    end;
    if SupportedMajor > HighestOfficeMajor then HighestOfficeMajor := SupportedMajor;
    if OlderMajor > HighestOfficeMajor then HighestOfficeMajor := OlderMajor;
    InstallLog('Office evidence [' + Host + '] supportedMajor=' + IntToStr(SupportedMajor) +
      ' olderMajor=' + IntToStr(OlderMajor));
  end;
  InstallLog('Detected supported Office hosts: ' + HostsSummary());
  InstallLog('Compatibility gate: windowsBuild=' + IntToStr(WindowsBuildDetected) +
    ' highestOfficeMajor=' + IntToStr(HighestOfficeMajor) +
    ' olderOffice=' + B2S(OlderOfficeDetected) + ' olderHosts=[' + OlderHostsSummary() + ']' +
    ' decision=' + IntToStr(CompatGateDecision(WindowsBuildDetected, HighestOfficeMajor, OlderOfficeDetected)));
end;

function CompatGateMessage(const Decision: Integer): String;
begin
  if Decision = 2 then Result := CustomMessage('CompatWindowsTooOld')
  else if Decision = 3 then Result := CustomMessage('CompatOfficeTooOld')
  else if Decision = 4 then
    { Keep the established first sentence: CI log checks match it. }
    { #13#10 must not start a line: Inno Setup preprocessing reads a
      line-initial # as a preprocessor directive and aborts. }
    Result := 'No supported desktop Excel, Word or PowerPoint installation was detected.' + #13#10 + CustomMessage('CompatOfficeNotFound')
  else Result := '';
end;

function RuntimeInView(const View: Integer; const KeyName: String): Boolean;
var Ver: String; Major: Integer;
begin
  Result := False;
  if not RegQueryStringValue(View, 'SOFTWARE\Microsoft\VSTO Runtime Setup\' + KeyName, 'Version', Ver) then exit;
  if Pos('.', Ver) = 0 then exit;
  Major := StrToIntDef(Copy(Ver, 1, Pos('.', Ver)-1), 0);
  if Major < 10 then exit;
  Result := True;
end;

function VstoInstallerExeExists(): Boolean;
begin
  { The deployment tool itself, in either Common Files view
    (same candidates install-vsto-trust.ps1 resolves). }
  { Non-empty base required: an unset variable must never
    become a root-relative probe. }
  Result := ((ExpandConstant('{%CommonProgramFiles(x86)}') <> '') and
      FileExists(ExpandConstant('{%CommonProgramFiles(x86)}') +
        '\Microsoft Shared\VSTO\10.0\VSTOInstaller.exe')) or
    ((ExpandConstant('{%CommonProgramFiles}') <> '') and
      FileExists(ExpandConstant('{%CommonProgramFiles}') +
        '\Microsoft Shared\VSTO\10.0\VSTOInstaller.exe'));
end;

function VstoRuntimeInstalled(): Boolean;
begin
  { Both Microsoft registration variants are valid; do not mistake v4 for missing runtime. }
  Result := RuntimeInView(HKLM32, 'v4R') or RuntimeInView(HKLM32, 'v4');
  if IsWin64 then Result := Result or RuntimeInView(HKLM64, 'v4R') or RuntimeInView(HKLM64, 'v4');
  { Registry-only presence misdiagnosed a broken runtime as
    trust-pending: the Version key survives a corrupt/manual
    runtime removal, the prerequisite was skipped, deployment
    failed, and Setup exited 11 ("choose Install") forever for
    a prompt that can never appear. No VSTOInstaller.exe means
    the runtime is not usable: run the repair/download path. }
  if Result and not VstoInstallerExeExists() then
  begin
    InstallLog('VSTO Runtime registry present but VSTOInstaller.exe missing; treating runtime as broken/missing.');
    Result := False;
  end;
  InstallLog('VSTO Runtime present=' + B2S(Result));
  if Result then RegDeleteValue(HKCU, 'Software\OMNIX\Setup', 'RuntimeRecoveryRequested');
end;

{ --- VSTO Runtime acquisition (bundled for Offline, download for Lite) --- }

function OnVstoDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  { Hard cap during the download, not only after it: the real
    redistributable is ~41.6 MB, so past 80 MB this is a
    compromised/redirected response filling the disk. Returning
    False aborts DownloadTemporaryFile. }
  if Progress > 80000000 then
  begin
    Result := False;
    exit;
  end;
  Result := True;
  { Silent installs have no visible wizard; touching WizardForm controls
    from the download-progress callback is unnecessary and unsafe there.
    Progress is still bounded by the download itself and logged on exit. }
  if WizardSilent then exit;
  try
    if ProgressMax > 0 then
      WizardForm.StatusLabel.Caption := FmtMessage(
        CustomMessage('VstoDownloadingProgress'), [IntToStr((Progress * 100) div ProgressMax)]);
  except
  end;
end;

{ Authenticode check via PowerShell: valid signature, Microsoft signer
  (anchored O= component, so a lookalike subject such as
  O=Microsoft Corporation Ltd cannot pass). Runs for BOTH the downloaded
  (Lite) and bundled (Offline) redistributable before either is executed
  elevated: a tampered Offline payload must not get a UAC prompt for an
  unverified binary. }
function VerifyMicrosoftSignature(const FilePath: String): Boolean;
var
  EscapedPath, Params: String;
  ResultCode: Integer;
begin
  Result := False;
  EscapedPath := FilePath;
  StringChange(EscapedPath, '''', '''''');
  { Identity, not just any Microsoft signature: a renamed Microsoft
    binary (or another Microsoft redistributable) must not pass as
    the VSTO Runtime. OriginalFilename + product/company + size
    bounds pin it to vstor_redist.exe. }
  Params := '-NoProfile -NonInteractive -Command "$s = Get-AuthenticodeSignature -LiteralPath ''' +
    EscapedPath + '''; $v = [Diagnostics.FileVersionInfo]::GetVersionInfo(''' +
    EscapedPath + '''); $len = (Get-Item -LiteralPath ''' + EscapedPath +
    ''').Length; if ($s.Status -eq ''Valid'' -and $s.SignerCertificate.Subject -match ' +
    '''(^|,\s*)O=Microsoft Corporation(,|$)'' -and ' +
    '$v.OriginalFilename -eq ''vstor_redist.exe'' -and ' +
    '$v.CompanyName -match ''Microsoft'' -and ' +
    '($v.ProductName -match ''Visual Studio|VSTO|Office'') -and ' +
    '$len -gt 10000000 -and $len -lt 104857600) { exit 0 } else { exit 1 }"';
  { Bounded: Get-AuthenticodeSignature can stall on a revocation
    network check; a timeout (124) fails the check closed. }
  if RunBoundedTool(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'), Params,
       120000, ResultCode) then
    Result := (ResultCode = 0);
  InstallLog('VSTO redistributable identity+signature check pass=' + B2S(Result));
end;

{ Resolves a local vstor_redist.exe to run, or returns False with a user-facing
  error. Called from PrepareToInstall, i.e. before any existing OMNIX
  installation is touched, so every failure here preserves it. }
function AcquireVstoRedist(var VstoExe, ErrorMessage: String): Boolean;
var
  DownloadedBytes: Int64;
begin
  Result := False;
  ErrorMessage := '';
  VstoExe := ExpandConstant('{tmp}') + '\vstor_redist.exe';
#ifdef OfflineBundle
  { Silent Offline must not elevate a machine-wide prerequisite on
    assumed consent either (Lite already gates its download): a
    /VERYSILENT run cannot answer the UAC prompt it would trigger. }
  if WizardSilent and not HasSetupParam('ALLOWVSTOINSTALL') then
  begin
    InstallLog('VSTO_INSTALL_BLOCK: silent Offline install without /ALLOWVSTOINSTALL consent.');
    ErrorMessage := CustomMessage('VstoSilentOfflineConsent');
    exit;
  end;
  try ExtractTemporaryFile('vstor_redist.exe'); except end;
  if not FileExists(VstoExe) then
  begin
    ErrorMessage := CustomMessage('VstoBundledMissing');
    exit;
  end;
  { Same size band as the Lite download: the bundled copy had no
    size check at all, so a truncated/oversized payload reached
    the elevated run on signer evidence alone. }
  if (not FileSize64(VstoExe, DownloadedBytes)) or
     (DownloadedBytes < 10000000) or (DownloadedBytes > 80000000) then
  begin
    ErrorMessage := CustomMessage('VstoBundledSizeFailed');
    exit;
  end;
  if not VerifyMicrosoftSignature(VstoExe) then
  begin
    ErrorMessage := CustomMessage('VstoBundledSignatureFailed');
    exit;
  end;
  Result := True;
#else
  { Silent must not silently fetch ~39.9 MB and elevate the
    prerequisite on assumed consent: download consent is not
    elevation consent (Offline gates the same elevation behind
    /ALLOWVSTOINSTALL), so require both switches. Either download
    spelling counts: /OMNIXALLOWVSTODOWNLOAD (documented in the
    blocked message) or /ALLOWVSTODOWNLOAD. HasSetupParam only
    accepts a bare switch or explicit true value, never =0/=no. }
  if WizardSilent and not
     ((HasSetupParam('OMNIXALLOWVSTODOWNLOAD') or
       HasSetupParam('ALLOWVSTODOWNLOAD')) and
      HasSetupParam('ALLOWVSTOINSTALL')) then
  begin
    InstallLog('VSTO_DOWNLOAD_DECLINED: silent install without ' +
      '/OMNIXALLOWVSTODOWNLOAD + /ALLOWVSTOINSTALL consent switches.');
    ErrorMessage := CustomMessage('VstoSilentDownloadBlocked');
    exit;
  end;
  if WizardSilent then
    InstallLog('VSTO_DOWNLOAD_SILENT: silent install with explicit ' +
      '/OMNIXALLOWVSTODOWNLOAD consent; no consent prompt shown (intentional).')
  else if MsgBox(CustomMessage('VstoDownloadPrompt'),
         mbConfirmation, MB_YESNO or MB_DEFBUTTON2) <> IDYES then
    begin
      InstallLog('VSTO_DOWNLOAD_DECLINED: user declined the prompt.');
      ErrorMessage := CustomMessage('VstoDownloadDeclined');
      exit;
    end
  else
    InstallLog('VSTO_DOWNLOAD_CONSENT: user accepted the prompt.');
  InstallLog('VSTO Runtime download starting (SHA-256 pinned=' +
    B2S('{#VstoSha256Text}' <> '') + '): {#VstoDownloadUrl}');
  try
    { Raises on network failure or SHA-256 mismatch (when a hash is pinned). }
    DownloadedBytes := DownloadTemporaryFile('{#VstoDownloadUrl}', 'vstor_redist.exe',
      '{#VstoSha256Text}', @OnVstoDownloadProgress);
  except
    InstallLog('VSTO_DOWNLOAD_ERROR: ' + GetExceptionMessage);
    ErrorMessage := CustomMessage('VstoDownloadFailed');
    exit;
  end;
  InstallLog('VSTO Runtime downloaded: ' + IntToStr(DownloadedBytes) + ' bytes.');
  { Size sanity mirroring the CI fetch gate: the real redistributable is
    ~41.6 MB, so anything under 10 MB is a truncated/error response, never
    a runnable prerequisite. Hash pin + Authenticode below remain the
    authority; this only fails faster with the same safe abort. }
  if (DownloadedBytes < 10000000) or (DownloadedBytes > 80000000) or
     (not FileExists(VstoExe)) then
  begin
    ErrorMessage := CustomMessage('VstoDownloadUnusable');
    exit;
  end;
  if not VerifyMicrosoftSignature(VstoExe) then
  begin
    ErrorMessage := CustomMessage('VstoDownloadSignatureFailed');
    exit;
  end;
  Result := True;
#endif
end;

procedure PreserveOfficeResiliencyState();
begin
  InstallLog('Office Resiliency state preserved unchanged.');
end;

{ Dual-deployment duplicates: Microsoft VSTOInstaller /Install creates its
  own Addins subkey (typically OMNIX.<Host>) next to the canonical OMNIX
  key this installer registers with |vstolocal. Left in place, real Office
  loads the add-in twice (duplicate tab/pane, double startup). Remove only
  OMNIX-named subkeys that are provably ours: the Manifest references this
  host's OMNIX.<Host>.vsto, or FriendlyName/Description match the exact
  pair the host projects ship. A foreign OMNIX-prefixed add-in is kept. }
function IsOwnedDuplicateAddinKey(const Host, RootKey, SubKeyName: String): Boolean;
var
  Key, Manifest, FriendlyName, Description: String;
begin
  Result := False;
  if Pos('OMNIX', Uppercase(SubKeyName)) <> 1 then exit;
  { The canonical OMNIX key and the legacy versioned OMNIX keys are
    owned by their own exact-manifest paths (RemoveOwnedRegistration /
    RemoveHostRegistration), never by the duplicate sweep. A
    WOW6432Node OMNIX key has no other owner path, so only there is
    the plain OMNIX name collected as a duplicate. }
  if (CompareText(SubKeyName, 'OMNIX') = 0) and
     (Pos('WOW6432NODE', Uppercase(RootKey)) = 0) then exit;
  Key := RootKey + '\' + SubKeyName;
  Manifest := '';
  FriendlyName := '';
  Description := '';
  RegQueryStringValue(HKCU, Key, 'Manifest', Manifest);
  RegQueryStringValue(HKCU, Key, 'FriendlyName', FriendlyName);
  RegQueryStringValue(HKCU, Key, 'Description', Description);
  Result := (Pos('OMNIX.' + Uppercase(Host) + '.VSTO', Uppercase(Manifest)) > 0) or
    { Pair-only ownership only when Manifest is truly absent: a
      pair key carrying another installation's (or a non-string,
      unreadable) Manifest was deleted by this sweep on pair
      evidence alone, stealing that registration. }
    ((CompareText(FriendlyName, 'OMNIX') = 0) and
     (CompareText(Description, 'OMNIX AI Office') = 0) and
     (Manifest = '') and
     (not RegValueExists(HKCU, Key, 'Manifest'))) or
    { Empty plain OMNIX key in the WOW6432Node root: no manifest, no
      friendly pair, no other owner path -- partial residue only.
      RegQueryStringValue also fails for a value that EXISTS with
      a non-string type (REG_BINARY/DWORD) or an unreadable ACL,
      which read as "empty" and destructively deleted a key that
      was never proven ours: require the values to be truly
      absent, not merely unreadable as strings. }
    ((CompareText(SubKeyName, 'OMNIX') = 0) and
     (Pos('WOW6432NODE', Uppercase(RootKey)) > 0) and
     (Manifest = '') and (FriendlyName = '') and (Description = '') and
     (not RegValueExists(HKCU, Key, 'Manifest')) and
     (not RegValueExists(HKCU, Key, 'FriendlyName')) and
     (not RegValueExists(HKCU, Key, 'Description'))) or
    { empty OMNIX.<Host> duplicate in ANY root: the exact
      VSTOInstaller add-in ID for this host with no values at
      all loads nothing and has no other owner path, yet it
      was neither removed nor counted by DuplicateAddinResidue
      (same predicate), so uninstall reported clean over it.
      Values must be truly absent, not unreadable as strings. }
    ((CompareText(SubKeyName, 'OMNIX.' + Host) = 0) and
     (Manifest = '') and (FriendlyName = '') and (Description = '') and
     (not RegValueExists(HKCU, Key, 'Manifest')) and
     (not RegValueExists(HKCU, Key, 'FriendlyName')) and
     (not RegValueExists(HKCU, Key, 'Description')));
end;

procedure RemoveDuplicateAddinKeysInRoot(const Host, RootKey: String);
var
  Names: TArrayOfString;
  I: Integer;
  Key: String;
begin
  if not RegGetSubkeyNames(HKCU, RootKey, Names) then
  begin
    { Enumeration failure on an EXISTING root (ACL, locked hive)
      is not absence: silently exiting left duplicates behind
      while uninstall reported clean. An absent root is fine. }
    if RegKeyExists(HKCU, RootKey) then
      UninstallWarn('REGISTRY_WARNING: add-in key enumeration failed, duplicate OMNIX keys may remain: HKCU\' + RootKey);
    exit;
  end;
  for I := 0 to GetArrayLength(Names) - 1 do
    if IsOwnedDuplicateAddinKey(Host, RootKey, Names[I]) then
    begin
      Key := RootKey + '\' + Names[I];
      DeleteRegKeyVerified(Key);
      if not RegKeyExists(HKCU, Key) then
        InstallLog('Removed duplicate OMNIX add-in key: HKCU\' + Key);
    end;
end;

{ Every per-user Addins root an OMNIX-shaped key can hide in, mirroring
  Get-AddinsRootPaths in office-registration-maintenance.ps1: canonical
  versionless, legacy 16.0/15.0, and the WOW6432Node residue root.
  Walking only the canonical root left legacy/WOW duplicates behind on
  install, stale cleanup and uninstall alike. HKLM (all-users, both
  registry views) is never written or deleted by this per-user
  installer; the maintenance audit reports such keys for an
  administrator. There is no ProgID/CLSID COM registration: OMNIX is a
  manifest-based VSTO add-in. }
procedure RemoveDuplicateAddinKeys(const Host: String);
begin
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\Microsoft\Office\' + Host + '\Addins');
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\Microsoft\Office\16.0\' + Host + '\Addins');
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\Microsoft\Office\15.0\' + Host + '\Addins');
  RemoveDuplicateAddinKeysInRoot(Host, 'Software\WOW6432Node\Microsoft\Office\' + Host + '\Addins');
end;

{ Read-only residue count for final uninstall verification: owned
  duplicate OMNIX.* keys in every root. Verification previously
  probed only the exact canonical/legacy/WOW names, so a surviving
  OMNIX.Excel duplicate in the canonical root (or any OMNIX.* in a
  legacy root) still reported a clean uninstall. An existing root
  that cannot be enumerated counts as residue, never as absent. }
function DuplicateAddinResidueInRoot(const Host, RootKey: String): Integer;
var
  Names: TArrayOfString;
  I: Integer;
begin
  Result := 0;
  if not RegGetSubkeyNames(HKCU, RootKey, Names) then
  begin
    if RegKeyExists(HKCU, RootKey) then Result := 1;
    exit;
  end;
  for I := 0 to GetArrayLength(Names) - 1 do
    if IsOwnedDuplicateAddinKey(Host, RootKey, Names[I]) then
      Result := Result + 1;
end;

function DuplicateAddinResidue(const Host: String): Integer;
begin
  Result :=
    DuplicateAddinResidueInRoot(Host, 'Software\Microsoft\Office\' + Host + '\Addins') +
    DuplicateAddinResidueInRoot(Host, 'Software\Microsoft\Office\16.0\' + Host + '\Addins') +
    DuplicateAddinResidueInRoot(Host, 'Software\Microsoft\Office\15.0\' + Host + '\Addins') +
    DuplicateAddinResidueInRoot(Host, 'Software\WOW6432Node\Microsoft\Office\' + Host + '\Addins');
end;

procedure RemoveHostRegistration(const Host: String);
var Key: String;
begin
  Key := Format(CanonicalRegAddinsFmt, [Host]);
  if RegKeyExists(HKCU, Key) then
  begin
    DeleteRegKeyVerified(Key);
    if not RegKeyExists(HKCU, Key) then
      InstallLog('Removed canonical OMNIX key: HKCU\' + Key);
  end;

  Key := Format(LegacyRegAddinsFmt, ['16.0', Host]);
  DeleteRegKeyVerified(Key);
  Key := Format(LegacyRegAddinsFmt, ['15.0', Host]);
  DeleteRegKeyVerified(Key);
  RemoveDuplicateAddinKeys(Host);
end;

{ Canonical manifest URI. Percent-encode the characters that would
  otherwise corrupt the URI or disagree with the maintenance script's
  System.Uri form: a profile folder with a space (common) must produce
  %20 here, or office-registration-maintenance.ps1 sees a mismatch,
  rewrites the value, and uninstall then fails to recognise its own
  registration. '%' is encoded first so existing escapes are not
  double-processed. Non-ASCII folders stay literal here; the
  maintenance script compares unescaped equivalence for those. }
{ App folder with trailing backslashes stripped, for embedding
  in a quoted command-line argument: a UNC-share-root install
  made the quoted InstallDir end in backslash-quote, a literal
  quote under Windows argv parsing, swallowing the next switch
  (-Remove/-Quiet) into the path and corrupting every helper
  call. The Param argument is required by the code constant
  used in the Icons section. }
function AppDirForCommandLine(Param: String): String;
begin
  Result := ExpandConstant('{app}');
  while (Length(Result) > 0) and
        (Copy(Result, Length(Result), 1) = '\') do
    Result := Copy(Result, 1, Length(Result) - 1);
  { A bare drive letter (C:) is drive-relative, not the root:
    C:\. names the root without a trailing backslash. }
  if (Length(Result) = 2) and (Copy(Result, 2, 1) = ':') then
    Result := Result + '\.';
end;

// The install folder with any trailing backslash stripped (a root or
// UNC-share install would otherwise produce a doubled separator), plus
// this host's deployment manifest file name.
function ManifestFilePath(const Host: String): String;
var App: String;
begin
  App := ExpandConstant('{app}');
  while (Length(App) > 0) and (Copy(App, Length(App), 1) = '\') do
    App := Copy(App, 1, Length(App) - 1);
  Result := App + '\OMNIX.' + Host + '.vsto';
end;

// System.Uri form of a forward-slashed absolute path: a drive path
// takes file:///C:/..., a UNC path takes file://server/share/... .
// Prefixing a UNC path with file:/// yields file://///server/...,
// which the maintenance scan would rewrite to the System.Uri form and
// uninstall would then fail to recognise as its own registration.
function ManifestUriPrefix(const P: String): String;
begin
  if Copy(P, 1, 2) = '//' then Result := 'file:'
  else Result := 'file:///';
end;

function ManifestUri(const Host: String): String;
var P: String;
begin
  P := ManifestFilePath(Host);
  StringChange(P, '\', '/');
  StringChange(P, '%', '%25');
  StringChange(P, ' ', '%20');
  StringChange(P, '#', '%23');
  Result := ManifestUriPrefix(P) + P + '|vstolocal';
end;

{ The maintenance script writes the System.Uri form of the manifest URI,
  which percent-encodes non-ASCII profile folders (UTF-8) and reserved
  characters that ManifestUri leaves literal. Reproduce that form here so
  uninstall still recognises its own registration after a maintenance
  repair rewrote it, instead of preserving it as another installation's. }
procedure AppendPercentByte(var Encoded: String; const B: Integer);
begin
    { IntToHex is Delphi SysUtils, NOT registered in Inno Pascal Script
    (ISCC 6.7.1 abort, line 840). Format %.2x is the registered form:
    zero-padded two-digit uppercase hex, matching System.Uri. }
  Encoded := Encoded + '%' + Format('%.2x', [B]);
end;

procedure AppendPercentUtf8(var Encoded: String; const Cp: Integer);
begin
  if Cp < $80 then AppendPercentByte(Encoded, Cp)
  else if Cp < $800 then
  begin
    AppendPercentByte(Encoded, $C0 or (Cp shr 6));
    AppendPercentByte(Encoded, $80 or (Cp and $3F));
  end
  else if Cp < $10000 then
  begin
    AppendPercentByte(Encoded, $E0 or (Cp shr 12));
    AppendPercentByte(Encoded, $80 or ((Cp shr 6) and $3F));
    AppendPercentByte(Encoded, $80 or (Cp and $3F));
  end
  else
  begin
    AppendPercentByte(Encoded, $F0 or (Cp shr 18));
    AppendPercentByte(Encoded, $80 or ((Cp shr 12) and $3F));
    AppendPercentByte(Encoded, $80 or ((Cp shr 6) and $3F));
    AppendPercentByte(Encoded, $80 or (Cp and $3F));
  end;
end;

function ManifestUriEncoded(const Host: String): String;
var
  P, Encoded: String;
  I, Code, NextCode, HighSurrogate: Integer;
begin
  P := ManifestFilePath(Host);
  StringChange(P, '\', '/');
  Encoded := '';
  I := 1;
  while I <= Length(P) do
  begin
    Code := Ord(P[I]);
    { Read the look-ahead before the test so the surrogate check never
      indexes past the end of the string, whatever the boolean
      evaluation order of the Pascal Script engine. }
    if I < Length(P) then NextCode := Ord(P[I + 1]) else NextCode := 0;
    if (Code >= $D800) and (Code <= $DBFF) and
       (NextCode >= $DC00) and (NextCode <= $DFFF) then
    begin
      HighSurrogate := Code;
      Code := $10000 + ((HighSurrogate - $D800) shl 10) + (NextCode - $DC00);
      AppendPercentUtf8(Encoded, Code);
      I := I + 2;
    end
    else if (Code > 127) or (Pos(P[I], ' %#[]^`') > 0) or
            (Code = 123) or (Code = 125) then
    begin
      AppendPercentUtf8(Encoded, Code);
      I := I + 1;
    end
    else
    begin
      Encoded := Encoded + P[I];
      I := I + 1;
    end;
  end;
  Result := ManifestUriPrefix(Encoded) + Encoded + '|vstolocal';
end;

{ True only when the key exists with no values and no subkeys. }
function IsEmptyRegKey(const Key: String): Boolean;
var
  Names: TArrayOfString;
begin
  Result := False;
  if not RegKeyExists(HKCU, Key) then exit;
  { Fail closed: a failed enumeration proves nothing about the key,
    so it must never be treated as empty and deleted. }
  if not RegGetValueNames(HKCU, Key, Names) then exit;
  if GetArrayLength(Names) > 0 then exit;
  if not RegGetSubkeyNames(HKCU, Key, Names) then exit;
  if GetArrayLength(Names) > 0 then exit;
  Result := True;
end;

procedure RemoveOwnedRegistration(const Key, Host: String);
var
  Actual, Expected, LegacyExpected, EncodedExpected: String;
  PlainExpected, ShortExpected, FriendlyName, Description: String;
begin
  Expected := ManifestUri(Host);
  EncodedExpected := ManifestUriEncoded(Host);
  { Pre-encoding installers (and only they) wrote the raw path, so a
    profile folder containing a space produced a literal-space URI.
    Accept that legacy form too, or uninstall would strand the key. }
  LegacyExpected := ManifestFilePath(Host);
  StringChange(LegacyExpected, '\', '/');
  { Other shapes of THIS installation's manifest that older/manual
    registration wrote: plain path, file:// (two slashes), and any of
    these without the |vstolocal suffix. All still name exactly this
    install folder's manifest file, so they are provably ours even
    when the FriendlyName/Description pair below is missing or altered;
    another installation's manifest (different folder) still compares
    unequal and is preserved. Surrounding whitespace is trimmed for
    the same reason: a padded own value must not survive uninstall and
    make Office chase a deleted manifest. }
  PlainExpected := ManifestFilePath(Host);
  ShortExpected := 'file://' + LegacyExpected + '|vstolocal';
  LegacyExpected := ManifestUriPrefix(LegacyExpected) + LegacyExpected + '|vstolocal';
  Actual := '';
  FriendlyName := '';
  Description := '';
  RegQueryStringValue(HKCU, Key, 'Manifest', Actual);
  Actual := Trim(Actual);
  RegQueryStringValue(HKCU, Key, 'FriendlyName', FriendlyName);
  RegQueryStringValue(HKCU, Key, 'Description', Description);
  if (CompareText(Actual, Expected) = 0) or
     (CompareText(Actual, EncodedExpected) = 0) or
     (CompareText(Actual, LegacyExpected) = 0) or
     (CompareText(Actual, ShortExpected) = 0) or
     (CompareText(Actual, PlainExpected) = 0) or
     (CompareText(Actual, PlainExpected + '|vstolocal') = 0) or
     (CompareText(Actual, Copy(Expected, 1, Length(Expected) - 10)) = 0) or
     (CompareText(Actual, Copy(EncodedExpected, 1, Length(EncodedExpected) - 10)) = 0) or
     (CompareText(Actual, Copy(LegacyExpected, 1, Length(LegacyExpected) - 10)) = 0) or
     (CompareText(Actual, Copy(ShortExpected, 1, Length(ShortExpected) - 10)) = 0) or
     { Align with maintenance/duplicate-sweep ownership: exact pair plus a
       manifest referencing this host's OMNIX deployment (ClickOnce cache,
       moved install) is ours, not another installation's. }
     ((CompareText(FriendlyName, 'OMNIX') = 0) and
      (CompareText(Description, 'OMNIX AI Office') = 0) and
      (Pos('OMNIX.' + Uppercase(Host) + '.VSTO', Uppercase(Actual)) > 0)) then
    DeleteRegKeyVerified(Key)
  else if Actual = '' then
  begin
    { Empty/partial own key (Partial own key clause): the exact FriendlyName/Description pair the host
      projects ship, but the Manifest value was lost or never written.
      It cannot load anything and no other installation can be using
      it, yet the old exact-manifest-only check preserved it through
      every stale cleanup and uninstall. A pair key WITH another
      installation's manifest is still preserved below. }
    { Pair-only delete only when Manifest is truly absent: a
      Manifest value that exists but is unreadable as a string
      (REG_BINARY, ACL) also reads Actual='' and may point at
      another installation -- deleting on empty evidence stole
      that registration. }
    if (CompareText(FriendlyName, 'OMNIX') = 0) and
       (CompareText(Description, 'OMNIX AI Office') = 0) and
       (not RegValueExists(HKCU, Key, 'Manifest')) then
      DeleteRegKeyVerified(Key)
    else if (Trim(FriendlyName) = '') and (Trim(Description) = '') and
       IsEmptyRegKey(Key) and
       (not RegValueExists(HKCU, Key, 'Manifest')) and
       (not RegValueExists(HKCU, Key, 'FriendlyName')) and
       (not RegValueExists(HKCU, Key, 'Description')) then
      { Completely empty OMNIX-named key (no values, no subkeys):
        it cannot load anything and no other installation can be
        using it, yet it was preserved with a warning through
        every uninstall. A key carrying any other value, or a
        value that exists but is unreadable as a string, stays
        preserved. }
      DeleteRegKeyVerified(Key)
    else if RegKeyExists(HKCU, Key) then
      UninstallWarn('UNINSTALL_WARNING: preserved registration owned by another installation: ' + Key);
  end
  else UninstallWarn('UNINSTALL_WARNING: preserved registration owned by another installation: ' + Key);
end;

procedure RemoveAddinRegistry();
var I: Integer; Host: String;
begin
  for I := 0 to 2 do
  begin
    if I = 0 then Host := 'Excel' else if I = 1 then Host := 'Word' else Host := 'PowerPoint';
    RemoveOwnedRegistration(Format(CanonicalRegAddinsFmt, [Host]), Host);
    RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['16.0', Host]), Host);
    RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['15.0', Host]), Host);
    RemoveDuplicateAddinKeys(Host);
  end;
end;

function HostWasDetected(const Host: String): Boolean;
var I: Integer;
begin
  Result := False;
  if HostList = nil then exit;
  for I := 0 to HostList.Count - 1 do
    if CompareText(HostList[I], Host) = 0 then begin Result := True; exit; end;
end;

{ A host that was registered by an earlier install but is no longer a
  supported installed Office (uninstalled, or replaced by a pre-2013
  version) must not keep a live OMNIX registration: a later older Office
  would try to load an add-in that no longer supports it. Only keys owned
  by this installation (manifest points into the install folder) or
  provable duplicates
  are removed; another installation's registration is preserved. }
procedure RemoveStaleHostRegistrations();
var I: Integer; Host: String;
begin
  for I := 0 to 2 do
  begin
    if I = 0 then Host := 'Excel' else if I = 1 then Host := 'Word' else Host := 'PowerPoint';
    if not HostWasDetected(Host) then
    begin
      RemoveOwnedRegistration(Format(CanonicalRegAddinsFmt, [Host]), Host);
      RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['16.0', Host]), Host);
      RemoveOwnedRegistration(Format(LegacyRegAddinsFmt, ['15.0', Host]), Host);
      RemoveDuplicateAddinKeys(Host);
    end;
  end;
end;

{ Snapshot every host's canonical registration before rewriting any
  of it, so a post-install verification failure can restore the
  previous working registration instead of leaving the new broken
  one (prior registration used to be deleted before the new write
  with no way back). }
procedure SnapshotRegistrations();
var
  I: Integer;
  Host, Key, Manifest, Friendly, Description: String;
  Load: Cardinal;
begin
  if RegSnapshot <> nil then RegSnapshot.Free;
  RegSnapshot := TStringList.Create;
  for I := 0 to 2 do
  begin
    if I = 0 then Host := 'Excel'
    else if I = 1 then Host := 'Word' else Host := 'PowerPoint';
    Key := Format(CanonicalRegAddinsFmt, [Host]);
    Manifest := ''; Friendly := ''; Description := ''; Load := 0;
    RegQueryStringValue(HKCU, Key, 'Manifest', Manifest);
    RegQueryStringValue(HKCU, Key, 'FriendlyName', Friendly);
    RegQueryStringValue(HKCU, Key, 'Description', Description);
    if not RegQueryDWordValue(HKCU, Key, 'LoadBehavior', Load) then
      Load := 999;
    RegSnapshot.Add(Host + '|' + IntToStr(Load) + '|' + Friendly +
      '|' + Description + '|' + Manifest);
  end;
end;

procedure RestoreRegistrations();
var
  I, P1, P2, P3, P4: Integer;
  Line, Host, Key, Rest: String;
  Load: Integer;
begin
  if RegSnapshot = nil then exit;
  for I := 0 to RegSnapshot.Count - 1 do
  begin
    Line := RegSnapshot[I];
    P1 := Pos('|', Line);
    Host := Copy(Line, 1, P1 - 1);
    Rest := Copy(Line, P1 + 1, Length(Line));
    P2 := Pos('|', Rest);
    Load := StrToIntDef(Copy(Rest, 1, P2 - 1), 999);
    Rest := Copy(Rest, P2 + 1, Length(Rest));
    P3 := Pos('|', Rest);
    P4 := Pos('|', Copy(Rest, P3 + 1, Length(Rest)));
    Key := Format(CanonicalRegAddinsFmt, [Host]);
    if (Load = 999) and (Copy(Rest, P3 + P4 + 1, Length(Rest)) = '') then
    begin
      DeleteRegKeyVerified(Key);
      Continue;
    end;
    RegWriteStringValue(HKCU, Key, 'Manifest',
      Copy(Rest, P3 + P4 + 1, Length(Rest)));
    RegWriteStringValue(HKCU, Key, 'FriendlyName',
      Copy(Rest, 1, P3 - 1));
    RegWriteStringValue(HKCU, Key, 'Description',
      Copy(Rest, P3 + 1, P4 - 1));
    if Load <> 999 then
      RegWriteDWordValue(HKCU, Key, 'LoadBehavior', Load);
    InstallLog('REGISTRATION_ROLLBACK [' + Host +
      ']: previous registration restored after verification failure.');
  end;
end;

function RegisterHost(const Host: String): Boolean;
var Key, Manifest, ReadBack, FriendlyReadBack, DescriptionReadBack: String; LoadReadBack: Cardinal;
  OldManifest, OldFriendly, OldDescription: String; OldLoad: Cardinal;
  HadOld, WritesOk: Boolean;
begin
  Result := False;
  if not IsHostInstalled(Host) then exit;
  if not FileExists(ExpandConstant('{app}') + '\OMNIX.' + Host + '.vsto') then
  begin
    InstallLog('REGISTRATION_ERROR [' + Host + ']: deployment manifest is missing.');
    exit;
  end;

  { Snapshot the working registration BEFORE removing it: the
    old shape deleted first and discarded every RegWrite
    result, so one failed write (ACL/locked hive) left Office
    with no OMNIX tab and no way back -- Inno rollback covers
    the Files section, never Code registry writes. }
  Key := Format(CanonicalRegAddinsFmt, [Host]);
  HadOld := RegQueryStringValue(HKCU, Key, 'Manifest', OldManifest);
  OldFriendly := ''; OldDescription := ''; OldLoad := 3;
  RegQueryStringValue(HKCU, Key, 'FriendlyName', OldFriendly);
  RegQueryStringValue(HKCU, Key, 'Description', OldDescription);
  RegQueryDWordValue(HKCU, Key, 'LoadBehavior', OldLoad);

  RemoveHostRegistration(Host);
  { Write the fully percent-encoded (System.Uri) form, not the partial
    ManifestUri form: a profile folder with non-ASCII characters (e.g. a
    Persian Windows username) or brackets/braces left literal is a
    malformed file URI for VSTO, and the maintenance script's unescaped
    comparison would call it correct and never repair it. ManifestUri
    remains only as a legacy form uninstall/stale-cleanup recognises. }
  Manifest := ManifestUriEncoded(Host);

  { Checked writes, LoadBehavior=3 LAST: Microsoft documents
    that a load error flips LoadBehavior 3 -> 2, where it stays.
    Writing 3 before Manifest existed let an Office start in
    between attempt the load, fail on the missing manifest, and
    leave the finished registration disabled until repair. }
  WritesOk := True;
  if not RegWriteStringValue(HKCU, Key, 'Description', 'OMNIX AI Office') then WritesOk := False;
  if not RegWriteStringValue(HKCU, Key, 'FriendlyName', 'OMNIX') then WritesOk := False;
  if not RegWriteStringValue(HKCU, Key, 'Manifest', Manifest) then WritesOk := False;
  if not RegWriteDWordValue(HKCU, Key, 'LoadBehavior', 3) then WritesOk := False;

  ReadBack := ''; LoadReadBack := 0;
  FriendlyReadBack := '';
  DescriptionReadBack := '';
  RegQueryStringValue(HKCU, Key, 'Manifest', ReadBack);
  RegQueryDWordValue(HKCU, Key, 'LoadBehavior', LoadReadBack);
  RegQueryStringValue(HKCU, Key, 'FriendlyName', FriendlyReadBack);
  RegQueryStringValue(HKCU, Key, 'Description', DescriptionReadBack);
  Result := WritesOk and (CompareText(ReadBack, Manifest) = 0) and (LoadReadBack = 3) and
    (CompareText(FriendlyReadBack, 'OMNIX') = 0) and
    (CompareText(DescriptionReadBack, 'OMNIX AI Office') = 0);
  InstallLog('Canonical VSTO registration [' + Host + '] path=HKCU\' + Key + ' manifest=' + ReadBack + ' load=' + IntToStr(LoadReadBack) + ' pass=' + B2S(Result));
  if not Result then
  begin
    if HadOld then
    begin
      { Restore the snapshot: a failed upgrade keeps the
        previous working tab instead of none. }
      RegWriteStringValue(HKCU, Key, 'Description', OldDescription);
      RegWriteStringValue(HKCU, Key, 'FriendlyName', OldFriendly);
      { Manifest before LoadBehavior, same order as RegisterHost:
        arming LoadBehavior first lets an Office start in between
        flip it 3 -> 2 on the missing-manifest load error. }
      RegWriteStringValue(HKCU, Key, 'Manifest', OldManifest);
      RegWriteDWordValue(HKCU, Key, 'LoadBehavior', OldLoad);
      InstallLog('REGISTRATION_ERROR [' + Host + ']: restored previous registration after failed write.');
    end
    else
      { No previous registration: clear the partial key so a
        half-written add-in never loads. }
      RemoveHostRegistration(Host);
  end;
end;

{ Ownership probe for the helper-missing fallback: 0 = task action
  points at THIS installation's office-registration-maintenance.ps1
  (exact token, mirroring Test-TaskBoundToThisInstall in
  install-maintenance-task.ps1), 3 = task exists for another
  installation, 4 = task absent, anything else = unknown. The
  fallback used to schtasks /Delete /F by name alone, breaking
  another OMNIX installation's logon repair when this install's
  helper file was missing. }
function MaintenanceTaskOwnership(): Integer;
var
  ScannerPath, Probe: String;
  ProbeExit: Integer;
begin
  Result := -1;
  ProbeExit := -1;
  ScannerPath := ExpandConstant('{app}') +
    '\office-registration-maintenance.ps1';
  StringChangeEx(ScannerPath, '''', '''''', True);
  Probe :=
    '-NoProfile -NonInteractive -Command "try{' +
    'Import-Module ScheduledTasks -ErrorAction Stop;' +
    '$t=Get-ScheduledTask -TaskName ''' + MaintenanceTaskName +
    ''' -TaskPath ''\'' -ErrorAction Stop;' +
    '$a=(@($t.Actions)|ForEach-Object{' +
    '([string]$_.Execute)+'' ''+([string]$_.Arguments)}) -join '' '';' +
    '$p=''(?i)(^|[\s\x22])''+[regex]::Escape(''' + ScannerPath +
    ''')+''($|[\s\x22])'';' +
    'if($a -match $p){exit 0}else{exit 3}}' +
    'catch{if($_.FullyQualifiedErrorId -match ' +
    '''CmdletizationQuery_NotFound'' -or ' +
    '$_.Exception.Message -match ''No MSFT_ScheduledTask'')' +
    '{exit 4};exit 5}"';
  RunSetupPowerShell(Probe, ProbeExit);
  Result := ProbeExit;
end;

procedure RemoveMaintenanceTask();
var ResultCode: Integer; Helper: String;
begin
  Helper := ExpandConstant('{app}') + '\install-maintenance-task.ps1';
  if FileExists(Helper) then
  begin
    { The helper removes the task only when its action points at this
      installation's scanner. If it reports failure (or deliberately kept
      a task owned by another OMNIX installation), never force-delete by
      name here: that would break the other installation's maintenance. }
    RunSetupPowerShell('-NoProfile -NonInteractive -File "' + Helper + '" -InstallDir "' + AppDirForCommandLine('') + '" -Remove', ResultCode);
    if ResultCode <> 0 then
      UninstallWarn('MAINTENANCE_WARNING: maintenance task removal helper exit=' + IntToStr(ResultCode) + '; task left as-is.')
    else if RegKeyExists(HKLM, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\' + MaintenanceTaskName) then
    begin
      { Helper succeeded and the task still exists: it belongs to
        another OMNIX installation and was deliberately kept.
        Record that, or final verification flags the other
        installation's task as this uninstall's residue. }
      MaintenanceTaskKeptForOtherInstall := True;
      InstallLog('Maintenance task belongs to another OMNIX installation and was kept.');
    end;
    exit;
  end;
  { Helper itself is gone (broken/partial install). Deleting by
    name alone also deleted ANOTHER installation's task (same
    name, scanner in its folder): probe ownership first and
    delete only when the action points at this installation. }
  InstallLog('MAINTENANCE_WARNING: install-maintenance-task.ps1 missing; probing maintenance task ownership.');
  ResultCode := MaintenanceTaskOwnership();
  if ResultCode = 4 then
  begin
    InstallLog('Maintenance task absent; nothing to remove.');
    exit;
  end;
  if ResultCode = 3 then
  begin
    MaintenanceTaskKeptForOtherInstall := True;
    InstallLog('Maintenance task belongs to another OMNIX installation and was kept.');
    exit;
  end;
  if ResultCode <> 0 then
  begin
    UninstallWarn('MAINTENANCE_WARNING: maintenance task ownership unknown; task left as-is.');
    exit;
  end;
  ResultCode := -1;
  if (not RunBoundedTool(ExpandConstant('{sys}') + '\schtasks.exe', '/Delete /TN "' + MaintenanceTaskName + '" /F', 60000, ResultCode)) or
     (ResultCode <> 0) then
    UninstallWarn('MAINTENANCE_WARNING: schtasks delete exit=' + IntToStr(ResultCode) + '; maintenance task may remain.');
  { Read back: a delete that reported success while the task
    remains must not read as clean. }
  ResultCode := -1;
  if not RunBoundedTool(ExpandConstant('{sys}') + '\schtasks.exe', '/Query /TN "' + MaintenanceTaskName + '"', 60000, ResultCode) then
    UninstallWarn('MAINTENANCE_WARNING: schtasks could not run; maintenance task presence unknown; maintenance task may remain.')
  else if ResultCode = 0 then
    UninstallWarn('MAINTENANCE_WARNING: maintenance task still present after schtasks delete; maintenance task may remain.');
end;

function InstallMaintenanceTask(): Boolean;
var ResultCode: Integer; Helper: String;
begin
  Result := False;
  Helper := ExpandConstant('{app}') + '\install-maintenance-task.ps1';
  if not FileExists(Helper) then exit;
  RunSetupPowerShell('-NoProfile -NonInteractive -File "' + Helper + '" -InstallDir "' + AppDirForCommandLine('') + '"', ResultCode);
  Result := (ResultCode = 0);
  InstallLog('Maintenance task install exit=' + IntToStr(ResultCode));
end;

function RunRegistrationMaintenance(): Boolean;
var ResultCode: Integer; ScriptPath: String;
begin
  Result := False;
  ScriptPath := ExpandConstant('{app}') + '\office-registration-maintenance.ps1';
  if not FileExists(ScriptPath) then exit;
  { -RequireInstalledHost: Setup already detected supported hosts, so a
    maintenance scan that suddenly finds none is a detection divergence
    and must fail here instead of passing vacuously with zero hosts. }
  RunSetupPowerShell('-NoProfile -NonInteractive -File "' + ScriptPath + '" -InstallDir "' + AppDirForCommandLine('') + '" -RequireInstalledHost -Quiet', ResultCode);
  Result := (ResultCode = 0);
  InstallLog('Immediate registration maintenance exit=' + IntToStr(ResultCode));
end;

function InitializeSetup(): Boolean;
var GateDecision: Integer; GateMessage: String;
begin
  Result := True;
  HostList := nil;
  OlderHostList := nil;
  InstallVerificationFailed := False;
  InstallTrustPending := False;
  VstoRestartNeeded := False;
  MaintenanceTaskInstalled := False;
  EvidenceFinalWritten := False;

  ForceDirectories(InstallerLogDir());
  InstallStage('InitializeSetup');
  InstallLog('=== OMNIX setup initialized ({#MyAppVersionText}{#VariantSuffix}) ===');
  { IsAdmin (elevated token) is logged, not blocked: same-account
    elevation and CI runners are legitimately elevated, and blocking
    them would break verified installs. Admin INSTALL MODE (all-users)
    is blocked below, and a positive session-user mismatch
    (different-account elevation, ui2207) is blocked by probe. }
  InstallLog('Install mode: adminInstallMode=' + B2S(IsAdminInstallMode) +
    ' isAdmin=' + B2S(IsAdmin) +
    ' (per-user install required; admin mode would register OMNIX under the wrong account)');
  if IsAdminInstallMode then
  begin
    InstallLog('ELEVATION_BLOCK: Setup is running in admin install mode; OMNIX is per-user only.');
    EvidenceFinalWritten := True;
    WritePreManagedEvidence('blocked_elevation', False, False, False, -1, -1);
    OmnixMsgBox(CustomMessage('AdminBlock'), mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  if RunningAsDifferentAccount() then
  begin
    InstallLog('ELEVATION_BLOCK: Setup token user differs from the interactive session user; OMNIX is per-user only.');
    EvidenceFinalWritten := True;
    WritePreManagedEvidence('blocked_different_account', False, False, False, -1, -1);
    OmnixMsgBox(CustomMessage('DifferentAccountBlock'), mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;

  DetectHosts();

  { Hard compatibility gate, before the wizard and before anything is
    touched: Windows 10/11 (build >= 10240) + Office 2013+. Applies to
    both Lite and Offline. Uninstall is never gated. }
  GateDecision := CompatGateDecision(WindowsBuildDetected, HighestOfficeMajor, OlderOfficeDetected);
  if GateDecision >= 2 then
  begin
    GateMessage := CompatGateMessage(GateDecision);
    Log(GateMessage);
    InstallLog('COMPAT_GATE_BLOCK decision=' + IntToStr(GateDecision) + ': ' + GateMessage);
    EvidenceFinalWritten := True;
    WritePreManagedEvidence('blocked_compat_gate', False, False, False, -1, -1);
    OmnixMsgBox(GateMessage, mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  if GateDecision = 1 then
  begin
    { Registration itself is version-agnostic (one canonical HKCU key
      per host, read by every Office version); the add-in's runtime gate
      keeps OMNIX passive inside the pre-2013 host. }
    InstallLog('COMPAT_GATE_WARN older Office hosts=[' + OlderHostsSummary() +
      ']; supported hosts=[' + HostsSummary() +
      ']; runtime gate keeps OMNIX passive in the older Office');
    OmnixMsgBox(CustomMessage('CompatOlderOfficeWarning') + #13#10 +
      '(' + OlderHostsSummary() + ')', mbInformation, MB_OK, IDOK);
  end;
  { Latest-attempt evidence: launching Setup and cancelling at the
    wizard must not leave a previous version's installed_verified
    evidence standing as if it described this attempt. ssInstall and
    ssPostInstall overwrite this with in-progress/final outcomes, and
    DeinitializeSetup marks a cancel before ssInstall as incomplete. }
  WritePreManagedEvidence('setup_started', False, False, False, -1, -1);
end;

procedure DeinitializeSetup();
begin
  if (not EvidenceFinalWritten) and (HostList <> nil) then
    WritePreManagedEvidence('setup_incomplete_or_cancelled',
      False, False, False, -1, -1);
end;

{ Uninstall recursively deletes the install folder, so Setup must never
  accept a /DIR pointing at an existing non-OMNIX folder (Documents, a
  profile, a drive root): uninstall would delete the user's own files.
  A fresh/empty folder, or a folder with real OMNIX identity, is safe.
  Identity is OMNIX.Core.dll PLUS at least one host DLL/.vsto: a lone
  unins000.exe is every Inno app's uninstaller (accepting it let Setup
  adopt -- and uninstall recursively delete -- a foreign application),
  a lone copied OMNIX.Excel.dll proves nothing, and a broken install
  missing only the Excel DLL must still be repairable in place. }
{ A root-like app folder (drive root, UNC share root with no
  component below the UNC share, extended/device prefix) must
  never be accepted or swept: uninstall recursively deletes the
  app folder, and \\server\share is the UNC drive root. }
function AppDirIsRootLike(const Path: String): Boolean;
var
  App: String;
  I, Slashes: Integer;
begin
  App := Path;
  while (Length(App) > 0) and (Copy(App, Length(App), 1) = '\') do
    App := Copy(App, 1, Length(App) - 1);
  Result := True;
  if Length(App) <= 3 then exit;
  if (Copy(App, 1, 4) = '\\?\') or (Copy(App, 1, 4) = '\\.\') then exit;
  if Copy(App, 1, 2) = '\\' then
  begin
    Slashes := 0;
    for I := 1 to Length(App) do
      if App[I] = '\' then Slashes := Slashes + 1;
    if Slashes < 4 then exit;
  end;
  Result := False;
end;

{ OMNIX payload identity of a folder: the core assembly
  plus at least one host assembly/manifest. Shared by the
  install folder check and the uninstall sweep gate. }
function AppHasOmnixIdentity(const App: String): Boolean;
begin
  Result := FileExists(App + '\OMNIX.Core.dll') and
    (FileExists(App + '\OMNIX.Excel.dll') or
     FileExists(App + '\OMNIX.Word.dll') or
     FileExists(App + '\OMNIX.PowerPoint.dll') or
     FileExists(App + '\OMNIX.Excel.vsto') or
     FileExists(App + '\OMNIX.Word.vsto') or
     FileExists(App + '\OMNIX.PowerPoint.vsto'));
end;

{ Capture the install folder identity while the payload is
  still present (usUninstall runs before declarative
  deletion; by usPostUninstall the identity files are
  already gone, so checking there would refuse every
  legitimate sweep). }
procedure CaptureAppIdentity();
begin
  AppIdentityCaptured :=
    AppHasOmnixIdentity(ExpandConstant('{app}'));
  if not AppIdentityCaptured then
    InstallLog('UNINSTALL_WARNING: install folder has no OMNIX payload identity; recursive sweep will be withheld and the folder reported as residue.');
end;

function IsSafeAppDir(): Boolean;
var
  App: String;
  FindRec: TFindRec;
  OmnixDllCount: Integer;
begin
  Result := False;
  App := ExpandConstant('{app}');
  while (Length(App) > 0) and (Copy(App, Length(App), 1) = '\') do
    App := Copy(App, 1, Length(App) - 1);
  if AppDirIsRootLike(App) then exit;
  { Never a user-content folder, even with an OMNIX marker
    dropped in it: uninstall recursively deletes the folder. }
  if (CompareText(App, UserProfilePath()) = 0) or
     (CompareText(App, ExpandConstant('{userdesktop}')) = 0) or
     ((UserProfilePath() <> '') and
      ((Pos(Uppercase(UserProfilePath() + '\Documents'),
            Uppercase(App)) = 1) or
       (Pos(Uppercase(UserProfilePath() + '\Downloads'),
            Uppercase(App)) = 1))) then exit;
  if not DirExists(App) then
  begin
    Result := True;
    exit;
  end;
  { Identity conjunction, never the Inno uninstaller alone: that file sits in
    EVERY Inno-installed program's folder, so /DIR=<another app>
    passed, payload merged over it, and uninstall then deleted the
    whole tree (ui2107). A healthy OMNIX install ships all four DLLs,
    but a BROKEN one (antivirus quarantine / a deleted DLL) must stay
    repairable by reinstalling over it (ui2207): requiring all four
    dead-ended the user -- DisableDirPage=yes means the blocked
    message's "choose another folder" was impossible, and the only
    path was manually deleting the folder. Two or more OMNIX DLLs,
    or one OMNIX DLL plus an OMNIX-only helper/manifest, is identity
    no foreign program folder has; a single stray DLL alone is not. }
  OmnixDllCount := 0;
  if FileExists(App + '\OMNIX.Excel.dll') then OmnixDllCount := OmnixDllCount + 1;
  if FileExists(App + '\OMNIX.Word.dll') then OmnixDllCount := OmnixDllCount + 1;
  if FileExists(App + '\OMNIX.PowerPoint.dll') then OmnixDllCount := OmnixDllCount + 1;
  if FileExists(App + '\OMNIX.Core.dll') then OmnixDllCount := OmnixDllCount + 1;
  if OmnixDllCount >= 2 then
  begin
    Result := True;
    exit;
  end;
  if AppHasOmnixIdentity(App) or
     ((OmnixDllCount = 1) and
      (FileExists(App + '\office-registration-maintenance.ps1') or
       FileExists(App + '\OMNIX.Excel.vsto') or
       FileExists(App + '\OMNIX.Word.vsto') or
       FileExists(App + '\OMNIX.PowerPoint.vsto'))) then
  begin
    Result := True;
    exit;
  end;
  { Fail closed (ui2207): an unenumerable folder (ACL/locked) was
    treated as empty/safe and payload merged over unknown files. }
  if not FindFirst(App + '\*', FindRec) then exit;
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') then exit;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
  Result := True;
end;

{ One-click update starts Setup while Office is open by definition.
  Aborting dead-ended the update (downloaded installer forgotten).
  Wait with Retry/Cancel so closing Office then Retry continues the
  same install; Cancel still aborts cleanly before touching files. }
function WaitForOfficeClose: Boolean;
begin
  Result := True;
  while IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or
        IsProcessRunning('powerpnt.exe') do
  begin
    if OmnixMsgBox(CustomMessage('CloseOfficeToUpdate'),
         mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      exit;
    end;
  end;
end;

{ Existing install version from the uninstall entry, two-number
  compare. Downgrading silently (older Setup over newer) stranded
  newer settings/registration shapes; block unless opted in. }
{ Leading-digit version component, saturating: a hand-edited
  DisplayVersion like 99999999999999999999.1 overflowed StrToIntDef
  and could wrap negative, silently allowing a downgrade. }
function VersionPartLeading(S: String): Integer;
var
  I, Value: Integer;
begin
  Result := -1;
  Value := 0;
  for I := 1 to Length(S) do
  begin
    if (S[I] < '0') or (S[I] > '9') then break;
    if Value < 100000000 then
      Value := Value * 10 + (Ord(S[I]) - Ord('0'));
    Result := Value;
  end;
end;

function InstalledVersionIsNewer(): Boolean;
var
  Ver: String;
  Major, Minor, NewMajor, NewMinor, DotPos: Integer;
begin
  Result := False;
  if not RegQueryStringValue(HKCU,
       'Software\Microsoft\Windows\CurrentVersion\Uninstall\' +
       '{D5F28A04-617E-4C29-8F5D-A014E8C6B537}_is1',
       'DisplayVersion', Ver) then exit;
  DotPos := Pos('.', Ver);
  if DotPos = 0 then exit;
  Major := VersionPartLeading(Copy(Ver, 1, DotPos - 1));
  Minor := VersionPartLeading(Copy(Ver, DotPos + 1, Length(Ver)));
  DotPos := Pos('.', '{#MyAppVersionText}');
  if DotPos = 0 then exit;
  NewMajor := VersionPartLeading(Copy('{#MyAppVersionText}', 1, DotPos - 1));
  NewMinor := VersionPartLeading(Copy('{#MyAppVersionText}', DotPos + 1, 10));
  if (Major < 0) or (Minor < 0) or (NewMajor < 0) or (NewMinor < 0) then exit;
  Result := (Major > NewMajor) or
    ((Major = NewMajor) and (Minor > NewMinor));
  if Result then
    InstallLog('DOWNGRADE_CHECK installed=' + Ver +
      ' setup={#MyAppVersionText} newer=yes');
end;


{ Installing into a different folder than the existing OMNIX (a /DIR
  override) orphans the old tree + uninstaller, steals its canonical
  registration, leaves its VSTO deployment/inclusion behind, and the
  maintenance task then refuses the new scanner. Refuse while the old
  folder still exists; a stale InstallLocation whose folder is gone
  may be overwritten. Uninstall the old copy first, or install over it. }
{ Long form of an existing path (8.3 alias resolved):
  the registry InstallLocation recorded by an install
  launched through a short path (C:\Users\ALI~1\...)
  compared textually against the long-form app dir refused
  its own upgrade as a "different folder". Resolve both
  sides through GetLongPathNameW; any failure keeps the
  original text (compare then behaves as before). }
function GetLongPathNameW(ShortPath: String;
  LongPath: String; BufferLength: Cardinal): Cardinal;
  external 'GetLongPathNameW@kernel32.dll stdcall';

function LongFormPath(const Path: String): String;
var
  Buffer, Candidate, Remainder: String;
  Len: Cardinal;
  Cut, I: Integer;
begin
  Result := Path;
  if Path = '' then exit;
  Candidate := Path;
  StringChange(Candidate, '/', '\');
  while (Length(Candidate) > 3) and
        (Candidate[Length(Candidate)] = '\') do
    Candidate := Copy(Candidate, 1, Length(Candidate) - 1);
  Remainder := '';
  { LongestExistingAncestor walk: GetLongPathNameW fails
    on a path that does not exist yet, so a fresh install
    folder under an 8.3 ancestor
    (C:\Users\ALI~1\...\OMNIX, OMNIX not yet created)
    stayed short-form and PreviousInstallDirConflict
    refused its own long-form upgrade as a different
    folder. Resolve the longest existing ancestor and
    re-attach the remainder; with no existing ancestor
    beyond the root/share the lexical form stands --
    a long name is never guessed. }
  while Candidate <> '' do
  begin
    Buffer := ' ';
    while Length(Buffer) < 32768 do
      Buffer := Buffer + Buffer;
    Len := GetLongPathNameW(Candidate, Buffer, 32768);
    if (Len > 0) and (Len < 32768) then
    begin
      Result := Copy(Buffer, 1, Len) + Remainder;
      exit;
    end;
    Cut := 0;
    for I := 1 to Length(Candidate) do
      if Candidate[I] = '\' then Cut := I;
    if Cut <= 3 then break;
    Remainder := Copy(Candidate, Cut,
      Length(Candidate) - Cut + 1) + Remainder;
    Candidate := Copy(Candidate, 1, Cut - 1);
  end;
  Result := Candidate + Remainder;
end;

function PreviousInstallDirConflict(): String;
var
  PrevDir, AppDir: String;
begin
  Result := '';
  if not RegQueryStringValue(HKCU,
       'Software\Microsoft\Windows\CurrentVersion\Uninstall\' +
       '{D5F28A04-617E-4C29-8F5D-A014E8C6B537}_is1',
       'InstallLocation', PrevDir) then exit;
  while (Length(PrevDir) > 0) and (Copy(PrevDir, Length(PrevDir), 1) = '\') do
    PrevDir := Copy(PrevDir, 1, Length(PrevDir) - 1);
  AppDir := ExpandConstant('{app}');
  while (Length(AppDir) > 0) and (Copy(AppDir, Length(AppDir), 1) = '\') do
    AppDir := Copy(AppDir, 1, Length(AppDir) - 1);
  if (PrevDir <> '') and
     (CompareText(LongFormPath(PrevDir),
        LongFormPath(AppDir)) <> 0) and
     DirExists(PrevDir) then
    Result := PrevDir;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var VstoExe, AcquireError, InstalledVersion: String; ResultCode, Decision, GateDecision: Integer; RecoveryRequested: Cardinal;
begin
  Result := '';
  NeedsRestart := False;
  InstallStage('PrepareToInstall');
  try
    if not IsSafeAppDir() then
    begin
      Result := CustomMessage('PrepareAppDirBlocked');
      InstallLog('APP_DIR_BLOCK: unsafe install folder refused: ' + ExpandConstant('{app}'));
      InstallStage('PrepareRefusedUnsafeAppDir');
      EvidenceFinalWritten := True;
      WritePreManagedEvidence('blocked_unsafe_app_dir', False, False, False, -1, -1);
      exit;
    end;
    if InstalledVersionIsNewer() and
       (Pos('/OMNIXALLOWDOWNGRADE', Uppercase(GetCmdTail)) = 0) then
    begin
      Result := CustomMessage('DowngradeBlocked');
      InstallLog('DOWNGRADE_BLOCK: newer OMNIX already installed');
      InstallStage('PrepareRefusedDowngrade');
      EvidenceFinalWritten := True;
      WritePreManagedEvidence('blocked_downgrade', False, False, False, -1, -1);
      exit;
    end;
    if PreviousInstallDirConflict() <> '' then
    begin
      Result := 'OMNIX is already installed in a different folder (' +
        PreviousInstallDirConflict() + '). Install over that folder, or ' +
        'uninstall the existing OMNIX first; installing a second copy ' +
        'would orphan the first. The existing installation was preserved.';
      InstallLog('APP_DIR_BLOCK: different-folder install refused; existing=' +
        PreviousInstallDirConflict());
      InstallStage('PrepareRefusedDifferentFolder');
      EvidenceFinalWritten := True;
      WritePreManagedEvidence('blocked_different_folder', False, False, False, -1, -1);
      exit;
    end;
    DetectHosts();
    InstallStage('PrepareHostsDetected hosts=[' + HostsSummary() + ']');
    { Re-check the hard gate here too (defense in depth): a refusal here
      still happens before any download or touching an existing install. }
    GateDecision := CompatGateDecision(WindowsBuildDetected, HighestOfficeMajor, OlderOfficeDetected);
    if GateDecision >= 2 then
    begin
      Result := CompatGateMessage(GateDecision);
      InstallLog('COMPAT_GATE_BLOCK (PrepareToInstall) decision=' + IntToStr(GateDecision));
      InstallStage('PrepareRefusedCompatGate');
      EvidenceFinalWritten := True;
      WritePreManagedEvidence('blocked_compat_gate', False, False, False, -1, -1);
      exit;
    end;
    if HostList.Count = 0 then
    begin
      InstallLog('NO_OFFICE_BLOCK: no supported Office host detected; install refused.');
      InstallStage('PrepareRefusedNoOffice');
      Result := CompatGateMessage(4);
      EvidenceFinalWritten := True;
      WritePreManagedEvidence('blocked_no_office', False, False, False, -1, -1);
      exit;
    end;
    if not WaitForOfficeClose() then
    begin
      InstallLog('OFFICE_OPEN_BLOCK: Office process running (or probe failed closed); install refused before touching files.');
      InstallStage('PrepareRefusedOfficeOpen');
      EvidenceFinalWritten := True;
      WritePreManagedEvidence('cancelled_office_open', False, False, False, -1, -1);
      Result := CustomMessage('PrepareOfficeOpenCancelled');
      exit;
    end;
    { Stop a running maintenance-scan instance (logon race) without
      removing the task registration: the scan holds the maintenance
      script Setup is about to replace and rewrites add-in registration,
      so racing it can lock payload files or resurrect stale keys
      mid-upgrade. Best effort only -- no task / not running is fine,
      and the task itself is repaired in place at ssPostInstall. }
    InstallStage('PrepareOfficeClosed');
    ResultCode := -1;
    RunBoundedTool(ExpandConstant('{sys}') + '\schtasks.exe', '/End /TN "' + MaintenanceTaskName + '"', 30000, ResultCode);
    InstallLog('Maintenance task running instance stop exit=' + IntToStr(ResultCode) + ' (best effort; task registration preserved)');
    if not IsDotNetInstalled(net48, 0) then
    begin
      InstallLog('DOTNET_BLOCK: .NET Framework 4.8 not detected; install refused.');
      InstallStage('PrepareRefusedDotNet');
      Result := CustomMessage('PrepareDotNetRequired');
      exit;
    end;
    if VstoRestartNeeded then
    begin
      InstallLog('RESTART_BLOCK: VSTO Runtime restart pending from a previous attempt.');
      InstallStage('PrepareRefusedRestartPending');
      NeedsRestart := True;
      Result := CustomMessage('PrepareRestartForVsto');
      exit;
    end;
    if not VstoRuntimeInstalled() then
    begin
      { Complete prerequisites before touching an existing OMNIX installation.
        Offline extracts the bundled redistributable; Lite downloads it from
        Microsoft (consent + hash/signature verification). Any failure aborts
        here, preserving the existing installation. }
      if not AcquireVstoRedist(VstoExe, AcquireError) then
      begin
        InstallLog('VSTO_ACQUIRE_BLOCK: ' + AcquireError);
        InstallStage('PrepareRefusedVstoAcquire');
        Result := AcquireError;
        exit;
      end;
      if not ShellExec('runas', VstoExe, '/q /norestart', '', SW_SHOW, ewWaitUntilTerminated, ResultCode) then
      begin
        InstallLog('VSTO_START_BLOCK: prerequisite could not be started (elevation declined or launch failure).');
        InstallStage('PrepareRefusedVstoStart');
        Result := CustomMessage('PrepareVstoStartFailed');
        exit;
      end;
      InstallLog('VSTO Runtime prerequisite exit=' + IntToStr(ResultCode));
      RecoveryRequested := 0;
      RegQueryDWordValue(HKCU, 'Software\OMNIX\Setup', 'RuntimeRecoveryRequested', RecoveryRequested);
      Decision := RuntimeDecision(ResultCode, VstoRuntimeInstalled(), RecoveryRequested <> 0);
      if (Decision = 1) or (Decision = 4) then
      begin
        RegWriteDWordValue(HKCU, 'Software\OMNIX\Setup', 'RuntimeRecoveryRequested', 1);
        VstoRestartNeeded := True;
        NeedsRestart := True;
        InstallLog('VSTO_RUNTIME_BLOCK: restart required after prerequisite, decision=' + IntToStr(Decision));
        InstallStage('PrepareRefusedVstoRestart');
        if Decision = 1 then
          Result := CustomMessage('PrepareRestartForVsto')
        else
          Result := CustomMessage('PrepareVstoUnverifiedRestart');
        exit;
      end;
      if Decision = 2 then
      begin
        InstallLog('VSTO_RUNTIME_BLOCK: runtime unverified after restart, decision=2');
        InstallStage('PrepareRefusedVstoUnverified');
        Result := CustomMessage('PrepareVstoUnverifiedAfterRestart');
        exit;
      end;
      if Decision <> 0 then
      begin
        InstallLog('VSTO_RUNTIME_BLOCK: prerequisite failed, decision=' + IntToStr(Decision) + ' exit=' + IntToStr(ResultCode));
        InstallStage('PrepareRefusedVstoFailed');
        Result := FmtMessage(CustomMessage('PrepareVstoFailedExit'), [IntToStr(ResultCode)]);
        exit;
      end;
    end;
    { Office may have been opened while the VSTO prerequisite was
      downloading/installing (the running check above predates it);
      copying over DLLs a live Office has loaded fails or half-upgrades.
      This is the last point Setup can still abort cleanly. }
    if not WaitForOfficeClose() then
    begin
      InstallLog('OFFICE_OPEN_BLOCK: Office opened during prerequisite phase; install refused before touching files.');
      InstallStage('PrepareRefusedOfficeOpenedDuringPrereq');
      Result := CustomMessage('PrepareOfficeOpenCancelled');
      exit;
    end;
    InstallStage('PreparePrerequisitesOk');
    InstallStage('PrepareToInstallComplete');
    InstallLog('PrepareToInstall hosts=[' + HostsSummary() + ']');
  except
    Result := FmtMessage(CustomMessage('PrepareOfficeDetectFailed'), [GetExceptionMessage]);
    InstallLog('OFFICE_DETECTION_ERROR: ' + GetExceptionMessage);
    InstallStage('PrepareRefusedException ' + Copy(GetExceptionMessage, 1, 160));
    EvidenceFinalWritten := True;
    WritePreManagedEvidence('blocked_prepare_exception', False, False, False, -1, -1);
  end;
end;

{ Setup exit codes beyond Inno Setup's own:
    0  installed and verified (add-in connected in Office), or a restart
       was requested by the VSTO Runtime prerequisite;
    10 installed but verification FAILED (registration, maintenance,
       payload identity, or the add-in did not connect even though
       Microsoft deployment/trust completed);
    11 installed and registered, but VSTO trust is still pending: the
       Microsoft deployment step did not complete (typically the
       publisher is not trusted yet) and the add-in therefore did not
       connect during verification. This is NOT a failed install: open
       Office once and choose Install when asked to trust OMNIX. }
function GetCustomSetupExitCode(): Integer;
begin
  if InstallVerificationFailed then Result := 10
  else if InstallTrustPending then Result := 11
  else Result := 0;
end;

function UpdateReadyMemo(const Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
  MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
#ifdef OfflineBundle
  Result := CustomMessage('ReadyMemoOffline') + NewLine +
#else
  Result := CustomMessage('ReadyMemoLite') + NewLine +
#endif
            FmtMessage(CustomMessage('ReadyMemoHosts'), [HostsSummary()]) + NewLine +
            CustomMessage('ReadyMemoRegistration') + NewLine;
  if OlderOfficeDetected then
    Result := Result + CustomMessage('CompatOlderOfficeWarning') +
      ' (' + OlderHostsSummary() + ')' + NewLine;
  Result := Result +
            FmtMessage(CustomMessage('ReadyMemoFolder'), [ExpandConstant('{app}')]) + NewLine + NewLine +
            CustomMessage('ReadyMemoTask') + NewLine +
            CustomMessage('ReadyMemoModifyOnly') + NewLine;
end;

{ A payload-manifest line is a RELATIVE path under the install
  folder (subdir payload included): reject rooted/drive/UNC
  forms, empty or dot segments and forward slashes, so a hostile
  or corrupt manifest can never aim the orphan sweep outside
  the install folder. }
{ NTFS 8.3 short-name alias segment ("OMNIXC~1.DLL" for
  OMNIX.Core.dll, "DEV-CE~1.TXT" for the dev-cert marker):
  every textual guard (protected names, current-manifest
  membership) compares long names, so an alias line in a
  tampered/corrupt manifest passed them all and DeleteFile
  resolved it onto the current/protected file. No shipped
  payload name carries a ~digit stem, so reject the shape. }
function SegmentIsShortName(const Seg: String): Boolean;
var
  Stem: String;
  I, DotPos: Integer;
begin
  Result := False;
  DotPos := Pos('.', Seg);
  if DotPos > 0 then
    Stem := Copy(Seg, 1, DotPos - 1)
  else
    Stem := Seg;
  I := Length(Stem);
  if (I < 3) or (Pos(Copy(Stem, I, 1), '0123456789') = 0) then
    exit;
  while (I > 0) and
        (Pos(Copy(Stem, I, 1), '0123456789') > 0) do
    I := I - 1;
  Result := (I > 1) and (Stem[I] = '~');
end;

{ Reserved DOS device stem (CON, PRN, AUX, NUL,
  COM1-9, LPT1-9, with or without an extension):
  Windows resolves 'CON\\OMNIX.Core.dll' and
  'NUL.dll' to a device, never to a payload file, so
  a planted manifest line aimed the sweep (and its
  pending retry record) at a device path forever. }
function SegmentIsReservedDevice(const Seg: String): Boolean;
var
  Stem: String;
  DotPos: Integer;
begin
  DotPos := Pos('.', Seg);
  if DotPos > 0 then
    Stem := Uppercase(Copy(Seg, 1, DotPos - 1))
  else
    Stem := Uppercase(Seg);
  { Parity with the C# device check (ui0137d26):
    Win32 trims the stem, so 'CON .txt' is the CON
    device; CONIN$/CONOUT$/CLOCK$, COM0/LPT0 and the
    superscript COM/LPT forms (U+00B9/B2/B3) are
    devices too and aimed the sweep the same way. }
  Stem := Trim(Stem);
  Result := (Stem = 'CON') or (Stem = 'PRN') or
    (Stem = 'AUX') or (Stem = 'NUL') or
    (Stem = 'CONIN$') or (Stem = 'CONOUT$') or
    (Stem = 'CLOCK$') or
    ((Length(Stem) = 4) and
     ((Copy(Stem, 1, 3) = 'COM') or
      (Copy(Stem, 1, 3) = 'LPT')) and
     ((Pos(Copy(Stem, 4, 1), '0123456789') > 0) or
      (Ord(Stem[4]) = $B9) or (Ord(Stem[4]) = $B2) or
      (Ord(Stem[4]) = $B3)));
end;

function SafePayloadRelativePath(const Rel: String): Boolean;
var
  I, J, SegStart, SegCount: Integer;
  Seg, SeenSegs: String;
  HasLetter: Boolean;
begin
  Result := False;
  if (Rel = '') or (Pos(':', Rel) > 0) or (Pos('/', Rel) > 0) or
     (Rel[1] = '\') or (Rel[Length(Rel)] = '\') then exit;
  { Whole-path cap (ui0407d26): one segment was capped
    at 255, but a multi-segment line past MAX_PATH once
    the app folder is prepended can never resolve in DeleteFile,
    so the pending retry record aimed at it forever.
    No shipped payload path is anywhere near 240. }
  if Length(Rel) > 240 then exit;
  SegStart := 1;
  SegCount := 0;
  SeenSegs := '';
  for I := 1 to Length(Rel) + 1 do
  begin
    if (I > Length(Rel)) or (Rel[I] = '\') then
    begin
      Seg := Copy(Rel, SegStart, I - SegStart);
      if (Seg = '') or (Seg = '.') or (Seg = '..') then exit;
      { Path depth / repeated segment (ui2137d26):
        segment shape was capped, but depth and
        repetition were not, so a resealed
        'alpha\beta\gamma\delta\epsilon\OMNIX.Core.dll'
        or 'runtimes\native\RUNTIMES\OMNIX.Core.dll'
        aimed the sweep and parent prune through
        nested/repeated non-payload folders. The
        deepest payload shape is
        runtimes\win-x64\native\<file> (four
        segments) and no payload path repeats a
        segment (Windows names are case-insensitive,
        so compare lowercased, delimited so a
        substring segment never false-matches). }
      SegCount := SegCount + 1;
      if SegCount > 4 then exit;
      if Pos('\' + Lowercase(Seg) + '\',
             '\' + SeenSegs + '\') > 0 then exit;
      if SeenSegs = '' then
        SeenSegs := Lowercase(Seg)
      else
        SeenSegs := SeenSegs + '\' + Lowercase(Seg);
      { NTFS caps one component at 255 chars: a longer
        segment can never resolve in DeleteFile, so the
        pending retry record aimed at it forever
        (ui0307d26; no payload segment is near 255).
        Segment-length cap (ui2207d26): the longest
        known payload segment is 48 chars
        (microsoft.office.tools.common.v4.0.
        utilities.dll), so a 65+ char segment is
        never payload and only aimed the sweep and
        parent prune at a non-payload name; refuse
        well above every known name. }
      if Length(Seg) > 64 then exit;
      { Windows-invalid segment characters: no real
        payload name carries <>:"/|?* or a control,
        and a planted 'OMNIX*.dll' line reached
        attrib.exe in DeleteFileClearReadOnly, which
        DOES expand wildcards (and a quote broke its
        command-line quoting). Non-ASCII too
        (ui0437d26): the manifest saver already
        refuses non-ASCII lines because the
        AnsiString body mangles them (a DBCS trail
        byte can even decode as a separator), so a
        resealed line carrying one never came from
        the saver and must not aim the sweep. DEL
        (127) too (ui0507d26): the saver refuses
        Ord = 127, the sweep allowed it. }
      { Interior metacharacter segment (ui1707d26):
        leading/trailing ASCII punctuation was
        refused, but an interior one ('foo&bar',
        'foo$bar', 'foo''bar', 'dir#x') still aimed
        the sweep and parent prune at a non-payload
        name and breaks the delete helpers' cmd/
        PowerShell quoting mid-name exactly like
        the edge forms. No payload segment carries
        any of them (known names are alphanumeric
        plus dot/underscore/hyphen/space), so refuse
        in the same per-character sweep; hyphen,
        underscore, dot and interior space stay
        allowed for names like fa-IR/win-x64. }
      for J := 1 to Length(Seg) do
        if (Pos(Copy(Seg, J, 1),
             '<>:"/|?*!#$%&''(),;=@[]^_`{}~+') > 0) or
           (Ord(Seg[J]) < 32) or (Ord(Seg[J]) >= 127) then
          exit;
      if SegmentIsReservedDevice(Seg) then exit;
      { Win32 strips trailing dots/spaces from each component:
        '.. \.. \Documents\file.txt' passed the segment test
        yet DeleteFile resolved it two levels up, and a dotted
        'OMNIX.Core.dll.' deleted the current payload DLL. }
      if (Seg[Length(Seg)] = '.') or
         (Seg[Length(Seg)] = ' ') then exit;
      { Leading-space segment (ui0537d26): no payload
        folder carries one, and the saver/loader Trim
        parity never produces it at line level, so a
        resealed ' dir\OMNIX.Core.dll' aimed the sweep
        and parent prune at a folder that is never
        payload. Refuse like the trailing-space form. }
      if Seg[1] = ' ' then exit;
      { Leading-dot segment (ui0607d26): no payload
        folder or file starts with a dot (payload
        basenames are OMNIX*/known names), so a
        resealed '.git\OMNIX.Core.dll' aimed the
        sweep and parent prune inside a hidden
        non-payload folder under the app dir. Refuse
        like the leading-space form. }
      if Seg[1] = '.' then exit;
      { Leading '#'/'-' segment (ui0637d26): no
        payload folder or file starts with either
        (payload basenames are OMNIX*/known names),
        so a resealed '#dir\OMNIX.Core.dll' or
        '-dir\OMNIX.Core.dll' aimed the sweep and
        parent prune inside a non-payload folder
        under the app dir. Refuse like the
        leading-dot form. }
      if (Seg[1] = '#') or (Seg[1] = '-') then exit;
      { Leading '+'/'~' segment (ui0707d26): no
        payload folder or file starts with either
        (payload basenames are OMNIX*/known names),
        so a resealed '+dir\OMNIX.Core.dll' or
        '~dir\OMNIX.Core.dll' aimed the sweep and
        parent prune inside a non-payload folder
        under the app dir. Refuse like the
        leading-'#'/'-' form. }
      if (Seg[1] = '+') or (Seg[1] = '~') then exit;
      { Leading '='/'@'/'!'/'%' segment (ui0737d26):
        cmd/batch metacharacters; no payload folder
        or file starts with any of them, so a resealed
        '=dir\OMNIX.Core.dll' aimed the sweep and
        parent prune inside a non-payload folder.
        Refuse like the leading-'+'/'~' form. }
      if (Seg[1] = '=') or (Seg[1] = '@') or
         (Seg[1] = '!') or (Seg[1] = '%') then exit;
      { Leading '('/')'/'&'/';' segment (ui1407d26):
        cmd grouping/separator metacharacters; no
        payload folder or file starts with any of
        them, so a resealed '&dir\OMNIX.Core.dll'
        aimed the sweep and parent prune inside a
        non-payload folder. Refuse like the
        leading-'='/'@' form. }
      if (Seg[1] = '(') or (Seg[1] = ')') or
         (Seg[1] = '&') or (Seg[1] = ';') then exit;
      { Leading caret/backtick/dollar/comma/bracket/
        brace segment (ui1437d26, backlog): cmd escape,
        PowerShell subexpression/variable and
        bracket grouping metacharacters; no payload
        folder or file starts with any of them, so a
        resealed '$dir\OMNIX.Core.dll' aimed the
        sweep and parent prune inside a non-payload
        folder. Refuse like the leading-'('/'&' form. }
      if (Seg[1] = '^') or (Seg[1] = '`') or
         (Seg[1] = '$') or (Seg[1] = ',') or
         (Seg[1] = '[') or (Seg[1] = ']') or
         (Seg[1] = '{') or (Seg[1] = '}') then exit;
      { Leading apostrophe/underscore segment
        (ui1507d26): the last ASCII punctuation
        leads not refused or Windows-invalid;
        no payload folder or file starts with
        either, so a resealed '_dir\OMNIX.Core.dll'
        aimed the sweep and parent prune inside a
        non-payload folder and an apostrophe lead
        breaks PowerShell single-quote strings in
        the delete helpers. Refuse like the
        leading-'^'/'$' form; this closes the
        ASCII punctuation class. }
      if (Seg[1] = '''') or (Seg[1] = '_') then exit;
      { Interior dot-run segment (ui1537d26): no
        payload segment carries '..' (known names
        use single dots, e.g. v4.0.utilities), so
        a resealed 'foo..bar\OMNIX.Core.dll' or
        'OMNIX..Core.dll' aimed the sweep and
        parent prune at a non-payload name that
        reads as traversal to every other tool
        that later parses the pending record.
        Refuse like the leading-dot form. }
      if Pos('..', Seg) > 0 then exit;
      { Trailing-punctuation segment (ui1637d26,
        backlog): leading ASCII punctuation and
        trailing dot/space were refused, but a
        segment ending in other punctuation
        ('dir#\OMNIX.Core.dll', 'OMNIX.Core.dll~',
        'foo_') still aimed the sweep and parent
        prune at a non-payload name (every payload
        segment ends alphanumeric: known names and
        extensions) and a trailing apostrophe/
        metacharacter breaks the delete helpers'
        quoting like the leading form. Refuse
        like the trailing-dot form. }
      if Pos(Copy(Seg, Length(Seg), 1),
             '!#$%&''()+,-;=@[]^_`{}~') > 0 then exit;
      { Adjacent-separator segment (ui1737d26):
        single interior hyphen/underscore/dot/
        space stay allowed (fa-IR, win-x64,
        v4.0.utilities), but a doubled or mixed
        pair ('foo--bar', 'foo__bar', 'foo  bar',
        'foo-.dll', 'foo .-bar', 'foo_ bar')
        still aimed the sweep and parent prune
        at a non-payload name; no payload
        segment carries any adjacent pair.
        Refuse like the dot-run form. }
      if (Pos('--', Seg) > 0) or
         (Pos('__', Seg) > 0) or
         (Pos('  ', Seg) > 0) or
         (Pos('-.', Seg) > 0) or
         (Pos('.-', Seg) > 0) or
         (Pos('_-', Seg) > 0) or
         (Pos('-_', Seg) > 0) or
         (Pos('. ', Seg) > 0) or
         (Pos(' .', Seg) > 0) or
         (Pos('- ', Seg) > 0) or
         (Pos(' -', Seg) > 0) or
         (Pos('_ ', Seg) > 0) or
         (Pos(' _', Seg) > 0) or
         (Pos('_.', Seg) > 0) or
         (Pos('._', Seg) > 0) then exit;
      { Single-character / all-digit segment
        (ui1807d26): no payload folder or file
        segment is one character or all digits
        (known segments are OMNIX*/fa-IR/win-x64/
        runtimes-style names), so a resealed
        'a\OMNIX.Core.dll' or
        '2026\OMNIX.Core.dll' aimed the sweep
        and parent prune inside a non-payload
        folder under the app dir. Refuse like
        the adjacent-separator form. }
      if Length(Seg) = 1 then exit;
      J := 1;
      while (J <= Length(Seg)) and
            (Pos(Copy(Seg, J, 1), '0123456789') > 0) do
        J := J + 1;
      if J > Length(Seg) then exit;
      { Letterless segment (ui1837d26): all-digit
        was refused, but a digit/punctuation-only
        segment ('2026.1', '12-34') still aimed
        the sweep and parent prune inside a
        non-payload folder; every payload segment
        carries an ASCII letter (OMNIX*/fa-IR/
        win-x64/runtimes). Refuse like the
        all-digit form. }
      HasLetter := False;
      for J := 1 to Length(Seg) do
        if Pos(Copy(Seg, J, 1),
             'ABCDEFGHIJKLMNOPQRSTUVWXYZ' +
             'abcdefghijklmnopqrstuvwxyz') > 0 then
          HasLetter := True;
      if not HasLetter then exit;
      { Digit-leading segment (ui1907d26):
        letterless was refused, but a digit-led
        segment ('2026a', '1abc') still aimed
        the sweep and parent prune inside a
        non-payload folder; every payload
        segment starts with an ASCII letter
        (OMNIX*/fa-IR/win-x64/runtimes).
        Refuse like the letterless form. }
      if Pos(Copy(Seg, 1, 1), '0123456789') > 0 then exit;
      { Two-character segment (ui1937d26):
        single-character was refused, but a
        two-character segment ('ab', 'a1')
        still aimed the sweep and parent
        prune inside a non-payload folder;
        the shortest payload segment is
        fa-IR (known names OMNIX*/win-x64/
        runtimes/native). Refuse like the
        single-character form. }
      if Length(Seg) = 2 then exit;
      { Three-character segment (ui2007d26):
        two-character was refused, but a
        three-character segment ('abc', 'a1b')
        still aimed the sweep and parent
        prune inside a non-payload folder;
        the shortest payload segment is
        fa-IR (known names OMNIX*/win-x64/
        runtimes/native). Refuse like the
        two-character form. }
      if Length(Seg) = 3 then exit;
      { Four-character segment (ui2037d26):
        three-character was refused, but a
        four-character segment ('abcd', 'a1b2')
        still aimed the sweep and parent
        prune inside a non-payload folder;
        the shortest payload segment is
        fa-IR (5; known names OMNIX*/win-x64/
        runtimes/native). Trailing dot/space,
        ADS colon, reserved-device and
        non-ASCII homoglyph segments were
        already refused above. Refuse like
        the three-character form. }
      if Length(Seg) = 4 then exit;
      { Single-character stem/tail segment
        (ui2107d26): length alone could not
        refuse five characters (fa-IR is a real
        payload segment), but a one-character
        stem or tail around a separator
        ('a.bcdef', 'abcde.f', 'a-bcdef',
        'abcde_f') still aimed the sweep and
        parent prune at a non-payload name;
        every payload segment carries 2+
        characters on both sides of any
        separator (fa-IR, win-x64,
        v4.0.utilities, OMNIX.Core.dll).
        Refuse like the four-character form. }
      if (Pos(Copy(Seg, 2, 1), '.-_') > 0) or
         (Pos(Copy(Seg, Length(Seg) - 1, 1), '.-_') > 0) then
        exit;
      { Interior-space segment (ui2007d26):
        leading/trailing space was refused,
        but an interior one ('my dir',
        'OMNIX Core.dll') still aimed the
        sweep and parent prune at a
        non-payload name; no payload segment
        carries a space (known names are
        alphanumeric plus dot/underscore/
        hyphen) and a space breaks the
        delete helpers' unquoted paths.
        Refuse like the leading-space form. }
      if Pos(' ', Seg) > 0 then exit;
      { Dotted folder segment (ui2237d26): dots
        were refused only leading/trailing/doubled
        or beside a separator, so a non-final
        dotted segment ('foo.bar\OMNIX.Core.dll',
        'v4.0\OMNIX.Core.dll') still aimed the
        sweep and parent prune inside a non-payload
        folder; every payload folder is dotless
        (runtimes/win-x64/native/fa-IR) and only
        the final file segment carries dots
        (OMNIX.Core.dll, v4.0.utilities). Refuse
        like the interior-space form. }
      if (I <= Length(Rel)) and
         (Pos('.', Seg) > 0) then exit;
      { Underscored folder segment (ui2337d26):
        like the dotted form, an underscored
        non-final segment ('foo_bar\OMNIX.Core.dll')
        still aimed the sweep and parent prune
        inside a non-payload folder; every payload
        folder is underscore-free
        (runtimes/win-x64/native/fa-IR) and only
        the final file segment may carry one.
        Refuse like the dotted-folder form. }
      if (I <= Length(Rel)) and
         (Pos('_', Seg) > 0) then exit;
      { Multi-hyphen folder segment (ui0007d27):
        one hyphen was allowed for fa-IR/win-x64,
        but a non-final segment with two or more
        ('foo-bar-baz\OMNIX.Core.dll') still aimed
        the sweep and parent prune inside a
        non-payload folder; every payload folder
        carries at most one hyphen
        (runtimes/win-x64/native/fa-IR) and only
        the final file segment may carry more
        (office-registration-maintenance.ps1).
        Refuse like the underscored-folder form. }
      if (I <= Length(Rel)) and
         (Pos('-', Seg) > 0) then
        if Pos('-', Copy(Seg, Pos('-', Seg) + 1,
               Length(Seg))) > 0 then exit;
      { Long folder segment (ui0107d27): the
        segment cap was 64, so a non-final
        segment over eight characters
        ('longfoldername\OMNIX.Core.dll') still
        aimed the sweep and parent prune inside
        a non-payload folder; the longest payload
        folder is runtimes (8; win-x64/native/
        fa-IR shorter) and only the final file
        segment may run longer
        (microsoft.office.tools.common.v4.0.
        utilities.dll). Refuse like the
        multi-hyphen-folder form. }
      if (I <= Length(Rel)) and
         (Length(Seg) > 8) then exit;
      { Uppercase folder segment (ui0137d27):
        folder length/hyphen/dot/underscore
        shape was refused, but an uppercase
        non-final segment outside the fa-IR
        shape ('Native\OMNIX.Core.dll',
        'RUNTIMES\OMNIX.Core.dll',
        'win-X64\OMNIX.Core.dll') still aimed
        the sweep and parent prune inside a
        non-payload folder; every payload
        folder is lowercase except the two-
        letter tail after a two-letter stem
        and hyphen (fa-IR; runtimes/win-x64/
        native all lowercase) and only the
        final file segment may carry other
        uppercase (OMNIX.Core.dll). Refuse
        like the long-folder form. }
      if I <= Length(Rel) then
        for J := 1 to Length(Seg) do
          if Pos(Copy(Seg, J, 1),
                 'ABCDEFGHIJKLMNOPQRSTUVWXYZ') > 0 then
            if not ((Length(Seg) = 5) and
                    (Seg[3] = '-') and (J > 3)) then
              exit;
      { Digit/hyphen-position folder segment
        (ui0207d27): folder case/length/hyphen-
        count shape was refused, but a digit
        outside the win-x64 shape ('runtim3s',
        'abc123', 'fa-1R') or a hyphen outside
        the fa-IR/win-x64 position ('abcd-ef',
        'ab-cdef') still aimed the sweep and
        parent prune inside a non-payload folder;
        every payload folder is letters only
        (runtimes/native), hyphen at 3 of 5
        (fa-IR) or hyphen at 4 of 7 with digits
        only as the last two (win-x64), and only
        the final file segment may carry other
        digit/hyphen shapes. Refuse like the
        uppercase-folder form. }
      if I <= Length(Rel) then
        for J := 1 to Length(Seg) do
        begin
          if Seg[J] = '-' then
            if not (((Length(Seg) = 5) and (J = 3)) or
                    ((Length(Seg) = 7) and (J = 4))) then
              exit;
          if Pos(Copy(Seg, J, 1), '0123456789') > 0 then
            if not ((Length(Seg) = 7) and
                    (Seg[4] = '-') and (J > 5)) then
              exit;
        end;
      { Mixed-case/win-tail folder segment
        (ui0237d27): hyphen position and digit
        position were refused, but a mixed-case
        fa-IR tail ('ab-cD', 'ab-Cd') or a
        non-win-x64 tail at hyphen 4 of 7
        ('abc-def', 'win-x6y') still
        aimed the sweep and parent prune inside
        a non-payload folder; the fa-IR tail is
        one case (both upper, shape-identical
        both lower pinned pass) and the win-x64
        tail is letter plus two digits, and
        only the final file segment may carry
        other tail shapes. Refuse like the
        digit/hyphen-position form. }
      if I <= Length(Rel) then
      begin
        if (Length(Seg) = 5) and (Seg[3] = '-') then
          if ((Pos(Copy(Seg, 4, 1),
                   'ABCDEFGHIJKLMNOPQRSTUVWXYZ') > 0) <>
              (Pos(Copy(Seg, 5, 1),
                   'ABCDEFGHIJKLMNOPQRSTUVWXYZ') > 0)) then
            exit;
        if (Length(Seg) = 7) and (Seg[4] = '-') then
          if (Pos(Copy(Seg, 5, 1),
                  'abcdefghijklmnopqrstuvwxyz') = 0) or
             (Pos(Copy(Seg, 6, 1), '0123456789') = 0) or
             (Pos(Copy(Seg, 7, 1), '0123456789') = 0) then
            exit;
      end;
      { Plain folder length segment
        (ui0307d27): hyphen position/tail and
        digit position were refused, but a
        plain hyphenless folder of length 5
        or 7 ('abcde', 'abcdefg') still aimed
        the sweep and parent prune inside a
        non-payload folder; the plain payload
        folders are native (6) and runtimes
        (8), and lengths 5/7 are only the
        fa-IR/win-x64 hyphen shapes, and only
        the final file segment may carry
        other lengths. Refuse like the
        mixed-case/win-tail form. }
      if I <= Length(Rel) then
        if ((Length(Seg) = 5) or
            (Length(Seg) = 7)) and
           (Pos('-', Seg) = 0) then exit;
      { Hyphen folder depth segment
        (ui0337d27): hyphen shape/tail and
        plain length were refused, but a
        hyphen folder at the wrong depth
        ('native\fa-IR\OMNIX.Core.dll',
        'win-x64\OMNIX.Core.dll' at top, a
        hyphen folder third) still aimed
        the sweep and parent prune inside a
        non-payload folder; the fa-IR shape
        is the top-level locale folder and
        the win-x64 shape sits second, under
        runtimes, and only the final file
        segment may carry other shapes.
        Refuse like the plain-length form. }
      if I <= Length(Rel) then
      begin
        if (Length(Seg) = 5) and (Seg[3] = '-') and
           (SegCount <> 1) then exit;
        if (Length(Seg) = 7) and (Seg[4] = '-') and
           (SegCount <> 2) then exit;
      end;
      { Plain folder depth segment
        (ui0407d27): hyphen folder depth and
        plain length were refused, but a plain
        6/8-char folder at the wrong depth
        ('native\OMNIX.Core.dll' at top,
        'fa-IR\runtimes\OMNIX.Core.dll', a plain
        folder second) still aimed the sweep
        and parent prune inside a non-payload
        folder; the runtimes shape is the
        top-level folder and the native shape
        sits third, under runtimes\win-x64, and
        only the final file segment may carry
        other shapes. Refuse like the hyphen-
        depth form. }
      if I <= Length(Rel) then
      begin
        if (Length(Seg) = 8) and (Pos('-', Seg) = 0) and
           (SegCount <> 1) then exit;
        if (Length(Seg) = 6) and (Pos('-', Seg) = 0) and
           (SegCount <> 3) then exit;
      end;
      { Exact plain folder name segment
        (ui0437d27): plain shape/depth was
        refused, but a plain wrong-name folder
        at the correct depth ('abcdefgh\' at
        top, 'runtimes\win-x64\abcdef\')
        still aimed the sweep and parent prune
        inside a non-payload folder; the plain
        payload folders are exactly runtimes
        at depth one and native at depth
        three, and only the final file segment
        may carry other names. Refuse like the
        plain-depth form. }
      if I <= Length(Rel) then
      begin
        if (SegCount = 1) and (Length(Seg) = 8) and
           (Seg <> 'runtimes') then exit;
        if (SegCount = 3) and
           (Seg <> 'native') then exit;
      end;
      { Exact hyphen folder name segment
        (ui0507d27): hyphen shape/depth and
        exact plain name were refused, but a
        hyphen wrong-name folder at the correct
        depth ('ab-cd\' at top,
        'runtimes\abc-d12\') still aimed the
        sweep and parent prune inside a
        non-payload folder; the hyphen payload
        folders are exactly fa-IR at depth one
        and win-x64 at depth two, closing the
        folder allowlist (fa-IR/runtimes/
        win-x64/native only), and only the
        final file segment may carry other
        names. Refuse like the exact-plain
        form. }
      if I <= Length(Rel) then
      begin
        if (SegCount = 1) and (Length(Seg) = 5) and
           (Seg <> 'fa-IR') then exit;
        if (SegCount = 2) and
           (Seg <> 'win-x64') then exit;
      end;
      if SegmentIsShortName(Seg) then exit;
      SegStart := I + 1;
    end;
  end;
  Result := True;
end;

{ Installer-owned top-level files are never payload orphans: a
  tampered/corrupt previous manifest listing unins000.exe/.dat
  made the upgrade sweep delete the uninstaller itself, and
  listing the dev-cert records/helper/OMNIX.cer stranded the
  trusted dev certificate with no identity record left. Inno
  numbers the uninstaller unins000, unins001, ... when one
  already exists, so match the whole pattern. }
function IsProtectedInstallFile(const Rel: String): Boolean;
var
  LowerName, Stem: String;
  I: Integer;
begin
  Result := True;
  if Pos('\', Rel) > 0 then
  begin
    Result := False;
    exit;
  end;
  LowerName := Lowercase(Rel);
  if (LowerName = 'dev-cert-thumbprint.txt') or
     (LowerName = 'dev-cert-thumbprint.pending.txt') or
     (LowerName = 'dev-cert-thumbprint.pending.txt.tmp-omnix') or
     (LowerName = 'dev-cert-thumbprint.pending.txt.bak-omnix') or
     (LowerName = 'omnix-payload-manifest.pending.txt.tmp-omnix') or
     (LowerName = 'omnix-payload-manifest.pending.txt.bak-omnix') or
     (LowerName = 'remove-dev-cert.ps1') or
     (LowerName = 'office-registration-maintenance.ps1') or
     (LowerName = 'omnix.cer') then exit;
  if (Copy(LowerName, 1, 5) = 'unins') and
     ((Copy(LowerName, Length(LowerName) - 3, 4) = '.exe') or
      (Copy(LowerName, Length(LowerName) - 3, 4) = '.dat')) then
  begin
    Stem := Copy(LowerName, 6, Length(LowerName) - 9);
    if Stem <> '' then
    begin
      for I := 1 to Length(Stem) do
        if Pos(Copy(Stem, I, 1), '0123456789') = 0 then
        begin
          Result := False;
          exit;
        end;
      exit;
    end;
  end;
  Result := False;
end;

{ After deleting a dropped subdir payload file, remove its now
  empty parent folders up to (never including) the install
  folder. RemoveDir fails on a non-empty folder, so user files
  keep their folder; a non-empty parent stops the climb. }
procedure PruneEmptyPayloadParents(const Rel: String);
var
  Parent: String;
  I, LastSlash: Integer;
begin
  Parent := Rel;
  while True do
  begin
    LastSlash := 0;
    for I := 1 to Length(Parent) do
      if Parent[I] = '\' then LastSlash := I;
    if LastSlash = 0 then exit;
    Parent := Copy(Parent, 1, LastSlash - 1);
    if not RemoveDir(ExpandConstant('{app}') + '\' + Parent) then
      exit;
  end;
end;

{ Manifest integrity seal: the last line is
  a '#sha256=' line with the hex of every byte before it,
  written by
  build/package.ps1 for the shipped manifest and by
  SavePayloadManifest below for the pending manifest.
  LoadPayloadManifest verifies it fail-closed: a missing
  or mismatched seal (planted, truncated, corrupted or
  pre-seal legacy manifest) loads as an EMPTY list, so no
  orphan/targeted sweep ever runs on it; the first upgrade
  from a pre-seal install therefore skips the orphan sweep
  once (residue is still removed by the uninstall tree
  sweep) instead of trusting unsigned text. This is
  tamper-evidence, NOT authenticity: an attacker who can
  write the install folder can recompute SHA-256. Real
  signing needs a stable keypair -- private key in Ali/CI
  custody, public key pinned here -- which does not exist
  yet and must never be committed; until then the
  payload-shaped-name and identity gates bound what even a
  resealed planted manifest can delete. }
function ManifestIntegrityOk(const Raw: AnsiString): Boolean;
var
  Text, Line, Expected: String;
  Body: AnsiString;
  I, LineStart, EndPos: Integer;
begin
  Result := False;
  Text := Raw;
  { Index scan only: copying the string once per
    trailing newline made a resealed manifest padded
    to the 1 MB cap with blank lines quadratic --
    ~10^11 bytes copied before the loader's raw-line
    cap ever ran, hanging install and uninstall. }
  EndPos := Length(Text);
  while (EndPos > 0) and
        ((Text[EndPos] = #10) or (Text[EndPos] = #13)) do
    EndPos := EndPos - 1;
  LineStart := 1;
  for I := 1 to EndPos do
    if Text[I] = #10 then LineStart := I + 1;
  Line := Trim(Copy(Text, LineStart, EndPos - LineStart + 1));
  if (Length(Line) <> 72) or
     (Copy(Line, 1, 8) <> '#sha256=') then exit;
  Expected := Lowercase(Copy(Line, 9, 64));
  for I := 1 to Length(Expected) do
    if Pos(Expected[I], '0123456789abcdef') = 0 then exit;
  Body := Copy(Raw, 1, LineStart - 1);
  Result := Lowercase(GetSHA256OfString(Body)) = Expected;
end;

{ Atomic pending store (backlog): overwriting the sealed
  pending manifest / dev-cert list in place meant a kill
  mid-write truncated it, the next load failed closed
  empty, and the retry record was lost forever. Write the
  whole new content to a sibling tmp, rename the old file
  to .bak-omnix, rename tmp into place, drop the bak. A
  crash between the renames leaves Path missing with the
  previous sealed content in .bak-omnix, which the loaders
  below recover; a crash elsewhere leaves either the old
  or the new complete file, never a truncated one. }
function SaveStringToFileAtomic(const Path: String;
  const Content: AnsiString): Boolean;
var
  TmpPath, BakPath: String;
begin
  Result := False;
  TmpPath := Path + '.tmp-omnix';
  BakPath := Path + '.bak-omnix';
  { A directory planted at the tmp/bak name made every
    save fail forever (DeleteFile cannot remove it):
    these names are OMNIX's own, drop the empty dir. }
  if DirExists(TmpPath) then RemoveDir(TmpPath);
  if DirExists(BakPath) then RemoveDir(BakPath);
  { Same for an empty directory planted at the target
    path itself: FileExists is False for a directory,
    so the tmp rename failed and every save failed
    forever with the retry record never persisted. }
  if DirExists(Path) then RemoveDir(Path);
  DeleteFile(TmpPath);
  if not SaveStringToFile(TmpPath, Content, False) then
  begin
    DeleteFile(TmpPath);
    exit;
  end;
  DeleteFile(BakPath);
  if FileExists(Path) then
    if not RenameFile(Path, BakPath) then
    begin
      DeleteFile(TmpPath);
      exit;
    end;
  if not RenameFile(TmpPath, Path) then
  begin
    if FileExists(BakPath) then
      RenameFile(BakPath, Path);
    DeleteFile(TmpPath);
    exit;
  end;
  DeleteFile(BakPath);
  Result := True;
end;

{ One pending-list file: True only when it exists, is
  within the pending list size cap and loads. The list
  is a few thumbprint lines; a planted huge file made
  LoadFromFile hang/OOM install and uninstall with no
  cap (the manifest loader already caps at 1 MB). }
function TryLoadLinesFile(const Path: String;
  Lines: TStringList): Boolean;
var
  ListSize: Int64;
begin
  Result := False;
  Lines.Clear;
  if not FileExists(Path) then exit;
  if (not FileSize64(Path, ListSize)) or
     (ListSize > 1048576) then exit;
  try
    Lines.LoadFromFile(Path);
  except
    Lines.Clear;
    exit;
  end;
  if Lines.Count > 4096 then
  begin
    Lines.Clear;
    exit;
  end;
  Result := True;
end;

{ Load lines recovering the .bak-omnix copy when the main
  file is missing (crash between the renames above),
  unreadable, or oversized: an unreadable/oversized main
  beside a good bak lost the dev-cert retry record --
  the bak was only consulted when the main was MISSING.
  An empty-but-readable main still wins (it is the newer
  state after a crash past the rename):
  oversized main falls back to bak, readable
  main never does (unreadable main falls back to bak
  is the same path). }
function LoadLinesWithBak(const Path: String;
  Lines: TStringList): Boolean;
begin
  Result := TryLoadLinesFile(Path, Lines);
  if not Result then
    Result := TryLoadLinesFile(Path + '.bak-omnix', Lines);
  if not Result then
    Lines.Clear;
end;

function SaveLinesAtomic(const Path: String;
  Lines: TStringList): Boolean;
var
  Content: AnsiString;
  Line: String;
  I, J: Integer;
begin
  Result := False;
  { Mirror the loader caps: never write a pending list the
    loader would refuse (over 4096 lines / 1 MB, or a
    non-ASCII/control line the AnsiString body mangles) --
    the atomic save already dropped the bak, so the next
    load fell back to nothing and the retry record was
    lost. Refusing keeps the previous file intact. }
  if Lines.Count > 4096 then exit;
  Content := '';
  for I := 0 to Lines.Count - 1 do
  begin
    { Extract first: chained Lines[I][J] indexing is unproven in
      Inno Pascal Script (only occurrence was here). }
    Line := Lines[I];
    for J := 1 to Length(Line) do
      if (Ord(Line[J]) > 127) or
         ((Ord(Line[J]) < 32) and
          (Line[J] <> #9)) or
         (Ord(Line[J]) = 127) then
        exit;
    if Length(Content) + Length(Lines[I]) + 2 >
       1048576 then
      exit;
    { An embedded CR/LF in a pending line split into
      extra lines on reload (a planted second
      thumbprint line): refuse the whole save, like
      the manifest saver, never write a list the
      loader reads back differently. }
    if (Pos(#13, Lines[I]) > 0) or
       (Pos(#10, Lines[I]) > 0) then
      exit;
    Content := Content + Lines[I] + #13#10;
  end;
  Result := SaveStringToFileAtomic(Path, Content);
end;

{ Writes a payload manifest with its integrity seal (one
  relative path per line, CRLF, then the #sha256= line).
  False when the write failed. }
function SavePayloadManifest(const Path: String;
  const Lines: TStringList): Boolean;
var
  Body: AnsiString;
  I, J, Kept: Integer;
  Line: String;
  Seen: TStringList;
begin
  { Never write a manifest LoadPayloadManifest would
    fail closed on: merged previous+pending lists can
    exceed the 4096-line load cap, and writing them
    anyway destroyed the pending retry record (next
    load = empty). Dedupe like the loader, and refuse
    past the cap, leaving any existing file intact;
    callers already warn and sweep in memory. }
  Result := False;
  Body := '';
  Kept := 0;
  Seen := TStringList.Create;
  try
    for I := 0 to Lines.Count - 1 do
    begin
      Line := Trim(Lines[I]);
      { A line with an embedded CR/LF would inject
        extra manifest entries under a valid seal;
        a real payload path never contains one. }
      if (Pos(#10, Line) > 0) or (Pos(#13, Line) > 0) then
        exit;
      { Same unloadable class by line length: the
        loader fails closed past a 1024-char line
        (a payload relative path is far shorter), so
        never seal one it would refuse. }
      if Length(Line) > 1024 then exit;
      { A non-ASCII line is lossily mangled by the
        AnsiString seal body (and DBCS codepages shift
        the loader's line offsets): the shipped payload
        is ASCII (package.ps1 MANIFEST_ASCII_GUARD), so
        refuse instead of sealing a corrupted name.
        A control character in a manifest line (tab,
        DEL, other C0) is the same unloadable class:
        no Windows payload path contains one, the
        pending-list saver already refuses them, and
        sealing one wrote a manifest the sweep could
        never match to a real file. }
      for J := 1 to Length(Line) do
        if (Ord(Line[J]) > 127) or
           (Ord(Line[J]) < 32) or
           (Ord(Line[J]) = 127) then exit;
      if (Line <> '') and (Copy(Line, 1, 8) <> '#sha256=') and
         (Seen.IndexOf(Line) < 0) then
      begin
        if Kept >= 4096 then exit;
        { Same unloadable-manifest class by size:
          4096 long lines (or one huge line) exceed
          the loader's 1048576-byte cap, so refuse
          before writing (74 = seal line + CRLF). }
        if Length(Body) + Length(Line) + 2 + 74 >
           1048576 then exit;
        Seen.Add(Line);
        Kept := Kept + 1;
        Body := Body + Line + #13#10;
      end;
    end;
  finally
    Seen.Free;
  end;
  Result := SaveStringToFileAtomic(Path,
    Body + '#sha256=' +
      Lowercase(GetSHA256OfString(Body)) + #13#10);
end;

{ One manifest file: True only when it exists, is
  within caps and its seal verifies. }
function TryLoadPayloadManifestFile(const Path: String;
  Lines: TStringList): Boolean;
var
  Raw: AnsiString;
  Text, Line: String;
  I, RawLines: Integer;
  ManifestSize: Int64;
begin
  Result := False;
  Lines.Clear;
  if not FileExists(Path) then exit;
  { A corrupt/hostile manifest must not hang or OOM ssInstall:
    a real payload manifest is a few KB. }
  if (not FileSize64(Path, ManifestSize)) or
     (ManifestSize > 1048576) then exit;
  if not LoadStringFromFile(Path, Raw) then exit;
  if not ManifestIntegrityOk(Raw) then
  begin
    Lines.Clear;
    exit;
  end;
  Text := Raw;
  Line := '';
  RawLines := 0;
  for I := 1 to Length(Text) do
  begin
    if Text[I] = #10 then
    begin
      { Raw-line cap, duplicates included: the kept
        cap below never trips on ~200k copies of the
        last entry inside the 1 MB size cap, and each
        copy rescanned the whole list in IndexOf --
        a resealed planted manifest hung ssInstall.
        A real manifest is a few hundred lines. }
      RawLines := RawLines + 1;
      if RawLines > 8192 then
      begin
        Lines.Clear;
        exit;
      end;
      if (Trim(Line) <> '') and
         (Copy(Trim(Line), 1, 8) <> '#sha256=') and
         (Lines.IndexOf(Trim(Line)) < 0) then
      begin
        { MANIFEST_LINE_CAP: the 1 MB size cap still
          allowed ~500k tiny lines driving the orphan
          sweep (and a pending-manifest load/save per
          duplicate locked orphan). A real payload is
          a few hundred files; past the cap the list
          is corrupt/hostile, so fail closed empty
          like an unsealed manifest. Duplicates are
          dropped on load for the same reason. }
        if Lines.Count >= 4096 then
        begin
          Lines.Clear;
          exit;
        end;
        Lines.Add(Trim(Line));
      end;
      Line := '';
    end
    else if Text[I] <> #13 then
    begin
      { Line-length cap: char-by-char concat of one
        resealed ~1 MB line is quadratic copying and
        hung the install; a payload relative path is
        far under 1024 chars. Fail closed empty. }
      if Length(Line) >= 1024 then
      begin
        Lines.Clear;
        exit;
      end;
      Line := Line + Text[I];
    end;
  end;
  if (Trim(Line) <> '') and
     (Copy(Trim(Line), 1, 8) <> '#sha256=') and
     (Lines.IndexOf(Trim(Line)) < 0) then
  begin
    if Lines.Count >= 4096 then
    begin
      Lines.Clear;
      exit;
    end;
    Lines.Add(Trim(Line));
  end;
  Result := True;
end;

{ Reads a payload manifest (one relative path per line) into a
  list; missing/unreadable/unsealed manifest = empty list
  (first install, pre-seal build, or tampered text: nothing
  provably ours to sweep). Crash between the renames in
  SaveStringToFileAtomic leaves the previous sealed
  manifest in .bak-omnix; a tampered/corrupt MAIN beside
  that sealed bak still recovers from the bak instead of
  losing the retry record -- the bak must pass the same
  seal and caps, so fail-closed is unchanged when both
  are bad. A valid main always wins over a stale bak. }
procedure LoadPayloadManifest(const Path: String; Lines: TStringList);
begin
  if TryLoadPayloadManifestFile(Path, Lines) then exit;
  if not TryLoadPayloadManifestFile(
       Path + '.bak-omnix', Lines) then
    Lines.Clear;
end;

{ Adds one name to the pending manifest, resealing it:
  never append to the integrity-sealed manifest (a raw
  append would break the seal and the next load would
  fail closed, losing the retry record). }
function AppendPendingPayloadName(const Name: String): Boolean;
var
  Pending: TStringList;
begin
  Pending := TStringList.Create;
  try
    LoadPayloadManifest(ExpandConstant('{app}') +
      '\OMNIX-payload-manifest.pending.txt', Pending);
    if Pending.IndexOf(Name) < 0 then
      Pending.Add(Name);
    Result := SavePayloadManifest(ExpandConstant('{app}') +
      '\OMNIX-payload-manifest.pending.txt', Pending);
  finally
    Pending.Free;
  end;
end;


{ A genuine payload manifest lists the payload identity
  itself (core + a host + the manifest). A truncated new
  manifest (1 line, not empty) made every previous name
  look dropped and the orphan sweep deleted the payload
  the Files section had just installed; a planted manifest
  listing user files deleted those. Neither may drive
  the sweep: identity entries are required on both. }
function ManifestHasOmnixIdentity(
  const Lines: TStringList): Boolean;
begin
  { Completeness floor: identity entries alone (core +
    one host + manifest, 3 lines) passed, so a current
    manifest truncated to just those made every other
    previous name look dropped and the sweep deleted
    the payload [Files] had just installed. A real
    payload manifest lists helpers/dependencies too
    (well over 12); below the floor the sweep is
    withheld and the pending record kept. }
  Result := (Lines <> nil) and (Lines.Count >= 12) and
    (Lines.IndexOf('OMNIX.Core.dll') >= 0) and
    (Lines.IndexOf('OMNIX-payload-manifest.txt') >= 0) and
    ((Lines.IndexOf('OMNIX.Excel.dll') >= 0) or
     (Lines.IndexOf('OMNIX.Word.dll') >= 0) or
     (Lines.IndexOf('OMNIX.PowerPoint.dll') >= 0) or
     (Lines.IndexOf('OMNIX.Excel.vsto') >= 0) or
     (Lines.IndexOf('OMNIX.Word.vsto') >= 0) or
     (Lines.IndexOf('OMNIX.PowerPoint.vsto') >= 0));
end;

{ Only payload-shaped NAMES are orphans. The manifest is
  unsigned text and its identity entries are copyable, so
  a planted previous manifest carrying identity lines plus
  "notes.txt" / "data.json" / "run.bat" / "mine.ps1" /
  "plugin.dll" passed the old payload-extension gate and
  the sweep deleted the user's file from the install
  folder. The shipped payload is a known flat set: OMNIX*
  names plus the exact helper/dependency names below
  (build/package.ps1 PAYLOAD_SWEEP_NAME_GUARD fails
  packaging if a future staged file is not sweep-shaped,
  so a renamed payload file cannot silently orphan).
  A subdir line is judged by its basename. }
function PayloadNameAllowed(
  const Rel: String): Boolean;
var
  LowerName, BaseName: String;
  I, LastSlash: Integer;
  Known: array[0..11] of String;
  CodeNames: array[0..12] of String;
begin
  CodeNames[0] := 'omnix.core.dll';
  CodeNames[1] := 'omnix.excel.dll';
  CodeNames[2] := 'omnix.excel.vsto';
  CodeNames[3] := 'omnix.excel.dll.manifest';
  CodeNames[4] := 'omnix.excel.dll.config';
  CodeNames[5] := 'omnix.word.dll';
  CodeNames[6] := 'omnix.word.vsto';
  CodeNames[7] := 'omnix.word.dll.manifest';
  CodeNames[8] := 'omnix.word.dll.config';
  CodeNames[9] := 'omnix.powerpoint.dll';
  CodeNames[10] := 'omnix.powerpoint.vsto';
  CodeNames[11] :=
    'omnix.powerpoint.dll.manifest';
  CodeNames[12] :=
    'omnix.powerpoint.dll.config';
  Known[0] := 'newtonsoft.json.dll';
  Known[1] :=
    'microsoft.office.tools.common.v4.0.utilities.dll';
  Known[2] := 'development-license.lic';
  Known[3] := 'readme-first.txt';
  Known[4] := 'dev-cert-thumbprint.txt';
  Known[5] := 'post-install-verify.ps1';
  Known[6] := 'install-vsto-trust.ps1';
  Known[7] := 'office-registration-maintenance.ps1';
  Known[8] := 'install-maintenance-task.ps1';
  Known[9] := 'remove-dev-cert.ps1';
  Known[10] := 'classify-dev-cert.ps1';
  Known[11] := 'payload-manifest.txt';
  LowerName := Lowercase(Rel);
  LastSlash := 0;
  for I := 1 to Length(LowerName) do
    if LowerName[I] = '\' then LastSlash := I;
  BaseName := Copy(LowerName, LastSlash + 1,
    Length(LowerName) - LastSlash);
  Result := False;
  { OMNIX.Core.dll, OMNIX.Excel.vsto, OMNIX.cer,
    OMNIX-payload-manifest.txt, OMNIX-build-identity.json,
    OMNIX-Diagnose.bat and any future OMNIX* payload --
    with a payload extension, so a user file that merely
    starts with the brand (OMNIX-notes.docx) is kept. }
  if Copy(BaseName, 1, 5) = 'omnix' then
  begin
    { Final-file OMNIX stem segment
      (ui0537d27): any OMNIX-prefixed basename
      with a payload extension was allowed, so
      a resealed 'omnixfoo.dll'/'omnix_foo.dll'/
      'omnix1.dll' aimed the sweep at a user
      file merely starting with the brand;
      every documented OMNIX payload name
      carries '.' or '-' after the stem
      (OMNIX.Core.dll, OMNIX.cer,
      OMNIX-payload-manifest.txt,
      OMNIX-Diagnose.bat). Refuse the
      separatorless form like a non-payload
      name. }
    if (Length(BaseName) <= 5) or
       ((Copy(BaseName, 6, 1) <> '.') and
        (Copy(BaseName, 6, 1) <> '-')) then
      exit;
    { OMNIX subfolder shape segment
      (ui0637d27): an OMNIX* name was allowed
      in any subfolder shape the folder checks
      let through ('runtimes\OMNIX.Core.dll',
      'runtimes\win-x64\OMNIX.Core.dll',
      'fa-IR\win-x64\OMNIX.Core.dll'), aiming
      the sweep at a user file in a wrong
      subfolder; the only OMNIX* subfolder
      payload shapes are the fa-IR satellite
      folder and runtimes\win-x64\native,
      plus the payload root. Refuse every
      other subfolder shape. }
    if LastSlash <> 0 then
      if not (((Copy(LowerName, 1, 6) = 'fa-ir\') and
               (LastSlash = 6)) or
              ((Copy(LowerName, 1, 24) =
                'runtimes\win-x64\native\') and
               (LastSlash = 24))) then
        exit;
    { Extension precision segment
      (ui0707d27): the generic sweep
      extensions (.txt/.json/.bat/.ps1/
      .lic/.cer) let a user file such as
      'OMNIX-notes.txt' in an allowed
      folder be swept. The only OMNIX*
      artifacts with those extensions are
      the exact root names below; every
      other OMNIX* payload is a code name
      with a dot after the stem
      (OMNIX.Core.dll, OMNIX.Excel.vsto,
      OMNIX.Excel.dll.manifest,
      OMNIX.Excel.dll.config, satellite
      OMNIX.Core.resources.dll), so
      'OMNIX-notes.dll' is refused too.
      build/package.ps1 mirrors this and
      fails packaging on a future staged
      name outside the shape. }
    if LastSlash = 0 then
      if (BaseName = 'omnix-payload-manifest.txt') or
         (BaseName = 'omnix-build-identity.json') or
         (BaseName = 'omnix-diagnose.bat') or
         (BaseName = 'omnix.cer') then
      begin
        Result := True;
        exit;
      end;
    if Copy(BaseName, 6, 1) <> '.' then
      exit;
    { Exact code-name segment (ui0737d27):
      any OMNIX.<anything> code extension
      swept, so a user 'OMNIX.notes.dll' at
      the root, in fa-IR or in native was
      deleted by a resealed manifest. The
      shipped code payload is exactly the
      13 root names above (package.ps1
      allowlist) plus the fa-IR satellite
      'omnix.core.resources.dll'; native
      carries no OMNIX.* file. A future
      staged name fails packaging until
      both lists grow together (the old
      generic '.dll.config' extension
      sweep is gone). }
    if LastSlash = 0 then
    begin
      for I := 0 to 12 do
        if BaseName = CodeNames[I] then
        begin
          Result := True;
          exit;
        end;
      exit;
    end;
    Result := (LastSlash = 6) and
      (BaseName = 'omnix.core.resources.dll');
    exit;
  end;
  { Known payload name root segment
    (ui0607d27): a subdir line was judged by
    basename only, so a resealed
    'fa-IR\readme-first.txt' or
    'runtimes\win-x64\native\newtonsoft.json.dll'
    aimed the sweep at a user file in a
    subfolder; every known helper/dependency
    ships flat at the payload root (only
    OMNIX* satellite/native files sit in
    subfolders). Known names are root-only. }
  if LastSlash <> 0 then exit;
  for I := 0 to 11 do
    if BaseName = Known[I] then
    begin
      Result := True;
      exit;
    end;
end;

function PathEntryExists(const Path: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := FindFirst(Path, FindRec);
  if Result then FindClose(FindRec);
end;

function PathIsReparsePoint(const Path: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if FindFirst(Path, FindRec) then
  begin
    try
      Result := (FindRec.Attributes and 1024) <> 0;
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ DeleteFile fails on read-only files and Inno has no
  SetFileAttributes: clear the attribute on that ONE regular
  file (never a link, never recursive) and retry. Without this
  a junction anywhere in the tree forced the no-follow walk
  and every read-only settings/skills file survived uninstall. }
function DeleteFileClearReadOnly(const Path: String): Boolean;
var ResultCode: Integer;
begin
  Result := DeleteFile(Path);
  if (not Result) and PathEntryExists(Path) and
     (not PathIsReparsePoint(Path)) then
  begin
    RunBoundedTool(ExpandConstant('{sys}') + '\attrib.exe',
      '-R "' + Path + '"', 30000, ResultCode);
    Result := DeleteFile(Path);
  end;
end;

{ True when the path itself or ANY ancestor component is a
  reparse point (junction/symlink): checking only the final base
  let TEMP=C:\link\Temp (link -> Documents) pass every string
  check while the sweep deleted Documents\OMNIX through the
  junctioned ancestor. Drive roots and the UNC server name are
  not checkable components; the UNC share itself is (DFS links
  live there). A non-existent component simply is not a reparse
  point (FindFirst fails), matching PathIsReparsePoint. }
function AncestorIsReparsePoint(const Path: String): Boolean;
var
  S, Prefix: String;
  I, J, Slashes: Integer;
  IsUnc: Boolean;
begin
  Result := False;
  S := Trim(Path);
  while (Length(S) > 1) and (S[Length(S)] = '\') do
    S := Copy(S, 1, Length(S) - 1);
  if S = '' then exit;
  IsUnc := Copy(S, 1, 2) = '\\';
  for I := 1 to Length(S) do
  begin
    if S[I] <> '\' then continue;
    Prefix := Copy(S, 1, I - 1);
    if IsUnc then
    begin
      Slashes := 0;
      for J := 1 to Length(Prefix) do
        if Prefix[J] = '\' then Slashes := Slashes + 1;
      { \\server alone (2 slashes) is not a filesystem object;
        \\server\share (3) and deeper are. }
      if Slashes < 3 then continue;
    end
    else if Length(Prefix) <= 3 then
      continue; { C: / C:\ root cannot be a junction }
    if PathIsReparsePoint(Prefix) then
    begin
      Result := True;
      exit;
    end;
  end;
  Result := PathIsReparsePoint(S);
end;


{ Capture the payload manifest while it still exists
  (usUninstall): declarative deletion removes the manifest
  file itself before usPostUninstall, so the identity-less
  targeted sweep below can only use this captured list. }
procedure CaptureUninstallPayloadManifest();
var
  PendingFiles: TStringList;
  I: Integer;
begin
  if UninstallPayloadFiles <> nil then
    UninstallPayloadFiles.Free;
  UninstallPayloadFiles := TStringList.Create;
  LoadPayloadManifest(ExpandConstant('{app}') +
    '\OMNIX-payload-manifest.txt', UninstallPayloadFiles);
  PendingFiles := TStringList.Create;
  try
    LoadPayloadManifest(ExpandConstant('{app}') +
      '\OMNIX-payload-manifest.pending.txt', PendingFiles);
    for I := 0 to PendingFiles.Count - 1 do
      if UninstallPayloadFiles.IndexOf(PendingFiles[I]) < 0 then
        UninstallPayloadFiles.Add(PendingFiles[I]);
  finally
    PendingFiles.Free;
  end;
end;

{ Identity-less partial install (core/host DLL gone, so
  the recursive sweep is withheld): delete exactly the
  files the captured, identity-carrying manifest lists --
  provably OMNIX's -- plus OMNIX's own pending records,
  and remove the folder only when it is then empty. User
  files added to the folder survive and are reported as
  residue by the caller. The uninstaller itself is Inno's
  to remove. True only when the folder is gone. }
function SweepCapturedPayloadFiles(): Boolean;
var
  I, J: Integer;
  Name, Parent, LowerName: String;
begin
  Result := False;
  if not ManifestHasOmnixIdentity(UninstallPayloadFiles) then
    exit;
  for I := 0 to UninstallPayloadFiles.Count - 1 do
  begin
    Name := Trim(UninstallPayloadFiles[I]);
    if (not SafePayloadRelativePath(Name)) or
       (not PayloadNameAllowed(Name)) then
      continue;
    LowerName := Lowercase(Name);
    if (Pos('\', Name) = 0) and
       (Copy(LowerName, 1, 5) = 'unins') and
       ((Copy(LowerName, Length(LowerName) - 3, 4) = '.exe') or
        (Copy(LowerName, Length(LowerName) - 3, 4) = '.dat')) then
      continue;
    Parent := '';
    for J := 1 to Length(Name) do
      if Name[J] = '\' then
        Parent := Copy(Name, 1, J - 1);
    if (Parent <> '') and
       AncestorIsReparsePoint(ExpandConstant('{app}') +
         '\' + Parent) then
    begin
      InstallLog('WARNING: targeted sweep kept file under a junctioned folder: ' + Name);
      continue;
    end;
    if FileExists(ExpandConstant('{app}') + '\' + Name) then
      if DeleteFileClearReadOnly(ExpandConstant('{app}') + '\' + Name) and
         not FileExists(ExpandConstant('{app}') + '\' + Name) then
        PruneEmptyPayloadParents(Name)
      else
        InstallLog('WARNING: targeted sweep could not remove: ' + Name);
  end;
  DeleteFile(ExpandConstant('{app}') +
    '\OMNIX-payload-manifest.pending.txt');
  DeleteFile(ExpandConstant('{app}') +
    '\OMNIX-payload-manifest.pending.txt.tmp-omnix');
  DeleteFile(ExpandConstant('{app}') +
    '\OMNIX-payload-manifest.pending.txt.bak-omnix');
  DeleteFile(ExpandConstant('{app}') +
    '\dev-cert-thumbprint.pending.txt');
  DeleteFile(ExpandConstant('{app}') +
    '\dev-cert-thumbprint.pending.txt.tmp-omnix');
  DeleteFile(ExpandConstant('{app}') +
    '\dev-cert-thumbprint.pending.txt.bak-omnix');
  { Fallback helper-log segment (ui0807d27):
    shipped helpers (install-vsto-trust,
    remove-dev-cert, post-install-verify)
    fall back to app\logs\*.log when the
    LocalAppData known folder and env are
    both unusable. Those runtime logs are
    never in the payload manifest, so this
    targeted sweep stranded them and the
    folder. Delete exactly the seven known (ui0907d27)
    names (hardcoded, no manifest input;
    a junctioned logs folder is refused)
    and prune logs only when then empty,
    so a user file in logs\ is preserved
    and reported as residue. }
  if not AncestorIsReparsePoint(
       ExpandConstant('{app}') + '\logs') then
  begin
    DeleteFileClearReadOnly(ExpandConstant('{app}') +
      '\logs\vsto-deployment.log');
    DeleteFileClearReadOnly(ExpandConstant('{app}') +
      '\logs\install-debug.log');
    DeleteFileClearReadOnly(ExpandConstant('{app}') +
      '\logs\post-install-verify.log');
    DeleteFileClearReadOnly(ExpandConstant('{app}') +
      '\logs\install-events.jsonl');
    DeleteFileClearReadOnly(ExpandConstant('{app}') +
      '\logs\install-events.jsonl.1');
    DeleteFileClearReadOnly(ExpandConstant('{app}') +
      '\logs\pre-managed-evidence.json');
    DeleteFileClearReadOnly(ExpandConstant('{app}') +
      '\logs\omnix-bugs.json');
    RemoveDir(ExpandConstant('{app}') + '\logs');
  end;
  Result := RemoveDir(ExpandConstant('{app}')) or
    (not PathEntryExists(ExpandConstant('{app}')));
  if Result then
    InstallLog('Identity-less install folder removed by targeted sweep of manifest-listed files.');
end;

{ Drop ONE thumbprint line from the pending dev-cert record,
  keeping any older lines: the pending file is a list (a killed
  upgrade's rotated cert plus this upgrade's), and deleting the
  whole file after handling one line stranded the older cert
  in TrustedPublisher/Root forever with a clean report. }
procedure RemovePendingCertThumbprint(const Thumbprint: String);
var
  Lines: TStringList;
  I: Integer;
  PendingPath: String;
begin
  PendingPath := ExpandConstant('{app}') +
    '\dev-cert-thumbprint.pending.txt';
  Lines := TStringList.Create;
  try
    if not LoadLinesWithBak(PendingPath, Lines) then exit;
    for I := Lines.Count - 1 downto 0 do
      if CompareText(Trim(Lines[I]), Thumbprint) = 0 then
        Lines.Delete(I);
    if Lines.Count = 0 then
    begin
      DeleteFile(PendingPath);
      DeleteFile(PendingPath + '.bak-omnix');
      DeleteFile(PendingPath + '.tmp-omnix');
    end
    else
      SaveLinesAtomic(PendingPath, Lines);
  finally
    Lines.Free;
  end;
end;

{ Rotated/production upgrade: EVERY pending dev-cert line is a
  certificate no longer the marker's (this upgrade's previous
  marker plus older lines a killed upgrade left). ssPostInstall
  used to process only the previous marker, so older lines
  stayed trusted in CurrentUser TrustedPublisher/Root until
  uninstall -- forever, for a user who never uninstalls -- and
  with no marker at all the pending file was never even read.
  Remove each validated thumbprint identity-checked; only
  verified absence (or same-as-current) drops its line,
  otherwise the line stays for uninstall retry. }
procedure ProcessPendingDevCertLines();
var
  PendingLines: TStringList;
  LineIndex, CharIndex, ResultCode: Integer;
  LineThumbprint, CurrentThumbprint: String;
  HexOk: Boolean;
  Raw: AnsiString;
begin
  CurrentThumbprint := '';
  if FileExists(ExpandConstant('{app}') +
       '\dev-cert-thumbprint.txt') and
     LoadStringFromFile(ExpandConstant('{app}') +
       '\dev-cert-thumbprint.txt', Raw) then
  begin
    CurrentThumbprint := Trim(Raw);
    StringChange(CurrentThumbprint, ' ', '');
  end;
  PendingLines := TStringList.Create;
  try
    LoadLinesWithBak(ExpandConstant('{app}') +
      '\dev-cert-thumbprint.pending.txt', PendingLines);
    if (PreviousDevCertThumbprint <> '') and
       (PendingLines.IndexOf(PreviousDevCertThumbprint) < 0) then
      PendingLines.Add(PreviousDevCertThumbprint);
    for LineIndex := 0 to PendingLines.Count - 1 do
    begin
      LineThumbprint := Trim(PendingLines[LineIndex]);
      StringChange(LineThumbprint, ' ', '');
      if LineThumbprint = '' then continue;
      if CompareText(LineThumbprint, CurrentThumbprint) = 0 then
      begin
        RemovePendingCertThumbprint(LineThumbprint);
        continue;
      end;
      HexOk := Length(LineThumbprint) = 40;
      if HexOk then
        for CharIndex := 1 to Length(LineThumbprint) do
          if Pos(Uppercase(Copy(LineThumbprint, CharIndex, 1)),
               '0123456789ABCDEF') = 0 then
            HexOk := False;
      if not HexOk then
      begin
        InstallLog('WARNING: pending dev-cert line was not a valid hex thumbprint; no certificate store was touched.');
        RemovePendingCertThumbprint(LineThumbprint);
        continue;
      end;
      { Identity-checked helper removal, never raw certutil:
        the pending file is user-writable, and deleting any
        hex thumbprint planted there removed arbitrary
        CurrentUser TrustedPublisher/Root certificates. The
        helper proves the store copy is the self-signed
        CN=OMNIX dev certificate first; missing helper =
        no deletion, pending line kept for uninstall. }
      ResultCode := -1;
      if FileExists(ExpandConstant('{app}') +
           '\remove-dev-cert.ps1') then
        RunSetupPowerShell('-NoProfile -NonInteractive -File "' +
          ExpandConstant('{app}') + '\remove-dev-cert.ps1' +
          '" -InstallDir "' + AppDirForCommandLine('') +
          '" -Thumbprint ' + LineThumbprint,
          ResultCode);
      InstallLog('Rotated dev certificate removal helper exit=' +
        IntToStr(ResultCode));
      if RegKeyExists(HKCU,
           'Software\Microsoft\SystemCertificates\' +
           TrustedPubStore + '\Certificates\' +
           LineThumbprint) or
         RegKeyExists(HKCU,
           'Software\Microsoft\SystemCertificates\' +
           RootStore + '\Certificates\' +
           LineThumbprint) then
        InstallLog('WARNING: rotated dev certificate still present; pending record kept for uninstall retry.')
      else
      begin
        InstallLog('Removed rotated dev certificate from CurrentUser stores.');
        RemovePendingCertThumbprint(LineThumbprint);
      end;
    end;
  finally
    PendingLines.Free;
  end;
  PreviousDevCertThumbprint := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  I, ResultCode, TrustResultCode, VerifyResultCode: Integer;
  AllOk, DeploymentOk, RegistrationOk, MaintenanceOk: Boolean;
  DeploymentHelperRan: Boolean;
  SweepSafe, KeepPendingManifest: Boolean;
  CertPath, CertClassifier, DeploymentDetail, OrphanName: String;
  OrphanParent: String;
  PendingCertLines: TStringList;
  J: Integer;
  CurrentPayloadFiles, PendingPayloadFiles: TStringList;
  DeploymentDetailRaw, PrevCertRaw: AnsiString;
begin
  if CurStep = ssInstall then
  begin
    InstallStage('ssInstall');
    InstallLog('=== OMNIX install begin ===');
    { Office opened after PrepareToInstall's last check would lock
      DLLs mid-copy and half-upgrade. ssInstall is the last point
      before file replacement; aborting here rolls back cleanly. }
    if IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or
       IsProcessRunning('powerpnt.exe') then
    begin
      InstallLog('OFFICE_REOPENED_BLOCK: Office opened during install; aborting before file copy.');
      EvidenceFinalWritten := True;
      WritePreManagedEvidence('blocked_office_reopened', False, False, False, -1, -1);
      RaiseException('Excel, Word or PowerPoint was opened during installation. Close Office and run OMNIX Setup again; the existing installation was preserved.');
    end;
    WritePreManagedEvidence('install_in_progress', False, False, False, -1, -1);
    InstallVerificationFailed := True;
    InstallTrustPending := False;
    { Do NOT remove the maintenance task here: ssInstall is before file
      replacement, so cancelling Setup after this point rolls the files
      back but could never roll the task removal back -- the surviving
      previous installation would silently lose its logon repair scan.
      The task is repaired in place at ssPostInstall (Register -Force
      with ownership checks in the helper), and removed only by the
      uninstaller. }
    PreserveOfficeResiliencyState();
    { Capture the PREVIOUS payload manifest before [Files]
      overwrites it: ssPostInstall deletes previously-shipped
      files the new payload no longer contains. Without this,
      every dropped helper/DLL survived every upgrade forever
      ([Files] only overwrites same-named files). }
    if PreviousPayloadFiles <> nil then PreviousPayloadFiles.Free;
    PreviousPayloadFiles := TStringList.Create;
    LoadPayloadManifest(ExpandConstant('{app}') +
      '\OMNIX-payload-manifest.txt', PreviousPayloadFiles);
    { A killed/crashed earlier upgrade overwrote the manifest
      before its sweep ran: the pending copy it persisted is the
      only record of dropped files. Merge it back in. }
    PendingPayloadFiles := TStringList.Create;
    try
      LoadPayloadManifest(ExpandConstant('{app}') +
        '\OMNIX-payload-manifest.pending.txt', PendingPayloadFiles);
      for I := 0 to PendingPayloadFiles.Count - 1 do
        if PreviousPayloadFiles.IndexOf(PendingPayloadFiles[I]) < 0 then
          PreviousPayloadFiles.Add(PendingPayloadFiles[I]);
    finally
      PendingPayloadFiles.Free;
    end;
    { Persist BEFORE [Files] overwrites the manifest: in-memory
      capture alone meant a hard kill mid-upgrade orphaned every
      dropped file from all future sweeps. Deleted after the
      ssPostInstall sweep; uninstall tree sweep covers it too. }
    if PreviousPayloadFiles.Count > 0 then
    begin
      { Locked/read-only pending file must not abort the whole
        upgrade: the in-memory list still sweeps this run. }
      try
        if not SavePayloadManifest(ExpandConstant('{app}') +
             '\OMNIX-payload-manifest.pending.txt',
             PreviousPayloadFiles) then
          RaiseException('pending manifest write failed');
      except
        InstallLog('WARNING: pending payload manifest could not be persisted; sweep continues in memory.');
      end;
    end;
    { Capture the PREVIOUS dev-cert marker before [Files]
      overwrites/deletes it: a rotated certificate (or a
      production upgrade deleting the marker) otherwise
      stranded the old dev certificate in CurrentUser
      TrustedPublisher+Root forever -- uninstall only ever
      removed the current marker's thumbprint and reported
      clean. Persisted pending like the payload manifest so a
      killed upgrade cannot lose it; ssPostInstall removes the
      old certificate when it changed, uninstall retries from
      the pending file. }
    PreviousDevCertThumbprint := '';
    if FileExists(ExpandConstant('{app}') +
         '\dev-cert-thumbprint.txt') and
       LoadStringFromFile(ExpandConstant('{app}') +
         '\dev-cert-thumbprint.txt', PrevCertRaw) then
    begin
      PreviousDevCertThumbprint := Trim(PrevCertRaw);
      StringChange(PreviousDevCertThumbprint, ' ', '');
      if PreviousDevCertThumbprint <> '' then
      begin
        { Merge, never overwrite: a killed earlier upgrade left
          ITS rotated thumbprint pending and the marker already
          holds the newer cert; overwriting pending with the
          marker value lost the older certificate forever
          (rotation then saw previous == current and deleted
          the record). Same merge as the payload manifest. }
        PendingCertLines := TStringList.Create;
        try
          LoadLinesWithBak(ExpandConstant('{app}') +
            '\dev-cert-thumbprint.pending.txt',
            PendingCertLines);
          if PendingCertLines.IndexOf(
               PreviousDevCertThumbprint) < 0 then
            PendingCertLines.Add(PreviousDevCertThumbprint);
          if not SaveLinesAtomic(ExpandConstant('{app}') +
              '\dev-cert-thumbprint.pending.txt',
              PendingCertLines) then
            InstallLog('WARNING: pending dev-cert thumbprint could not be persisted.');
        finally
          PendingCertLines.Free;
        end;
      end;
    end;
    { Inno Setup owns file replacement and rollback; never delete the install tree here. }
  end;

  if CurStep = ssPostInstall then
  begin
    InstallStage('ssPostInstall');
    { Upgrade orphan fallback-log segment (ui0837d27):
      the exact seven (ui0907d27) app\logs helper logs were swept
      only on identity-less uninstall, so an upgrade
      kept the previous version's fallback logs
      forever (append logs grew unbounded, a stale
      vsto-deployment.log read as current). Sweep the
      exact seven (ui0907d27) now, before this run's helpers
      recreate what they need; a junctioned logs
      folder is refused and the folder is pruned
      only when then empty, so user files survive. }
    if not AncestorIsReparsePoint(
         ExpandConstant('{app}') + '\logs') then
    begin
      DeleteFileClearReadOnly(ExpandConstant('{app}') +
        '\logs\vsto-deployment.log');
      DeleteFileClearReadOnly(ExpandConstant('{app}') +
        '\logs\install-debug.log');
      DeleteFileClearReadOnly(ExpandConstant('{app}') +
        '\logs\post-install-verify.log');
      DeleteFileClearReadOnly(ExpandConstant('{app}') +
        '\logs\install-events.jsonl');
      DeleteFileClearReadOnly(ExpandConstant('{app}') +
        '\logs\install-events.jsonl.1');
      DeleteFileClearReadOnly(ExpandConstant('{app}') +
        '\logs\pre-managed-evidence.json');
      DeleteFileClearReadOnly(ExpandConstant('{app}') +
        '\logs\omnix-bugs.json');
      RemoveDir(ExpandConstant('{app}') + '\logs');
    end;
    { Stale payload from an older OMNIX survives [Files] (it only
      overwrites same-named files): classify-dev-cert.ps1 is no
      longer shipped at all, and a dev-cert marker whose OMNIX.cer
      is gone (production upgrade) made uninstall fail its cert
      identity check forever. Remove exactly those two orphans;
      a marker WITH its certificate is the current dev build's
      and stays. }
    { Upgrade orphan sweep from the captured previous manifest:
      flat basenames only (a separator or drive in a manifest
      line is never a path to follow), files only, and only
      names absent from the NEW manifest. }
    if PreviousPayloadFiles <> nil then
    begin
      CurrentPayloadFiles := TStringList.Create;
      KeepPendingManifest := False;
      try
        LoadPayloadManifest(ExpandConstant('{app}') +
          '\OMNIX-payload-manifest.txt', CurrentPayloadFiles);
        { An empty/truncated NEW manifest must never drive
          the sweep: every previous name would look dropped,
          including same-named files [Files] just installed
          -- a packaging regression would delete the new
          payload. A previous manifest without OMNIX
          identity entries is planted/corrupt, not ours.
          Both must carry identity (ManifestHasOmnixIdentity). }
        SweepSafe :=
          ManifestHasOmnixIdentity(CurrentPayloadFiles) and
          ManifestHasOmnixIdentity(PreviousPayloadFiles);
        if not SweepSafe then
        begin
          InstallLog('WARNING: payload manifest identity missing (new or previous); orphan sweep skipped, pending manifest kept.');
          KeepPendingManifest := True;
        end;
        if SweepSafe then
        for I := 0 to PreviousPayloadFiles.Count - 1 do
        begin
          OrphanName := Trim(PreviousPayloadFiles[I]);
          if (not SafePayloadRelativePath(OrphanName)) or
             IsProtectedInstallFile(OrphanName) or
             (not PayloadNameAllowed(OrphanName)) or
             (CompareText(OrphanName, 'OMNIX-payload-manifest.txt') = 0) or
             (CompareText(OrphanName,
                'OMNIX-payload-manifest.pending.txt') = 0) then
            continue;
          if CurrentPayloadFiles.IndexOf(OrphanName) >= 0 then continue;
          { A junctioned payload subdir ancestor aims the delete
            outside the install folder (sync tool / planted
            link): skip and keep the pending record instead of
            deleting through the link. }
          OrphanParent := '';
          for J := 1 to Length(OrphanName) do
            if OrphanName[J] = '\' then
              OrphanParent := Copy(OrphanName, 1, J - 1);
          if (OrphanParent <> '') and
             AncestorIsReparsePoint(ExpandConstant('{app}') +
               '\' + OrphanParent) then
          begin
            InstallLog('WARNING: stale payload under a junctioned folder kept: ' + OrphanName);
            if not AppendPendingPayloadName(OrphanName) then
              InstallLog('WARNING: pending record could not be persisted for: ' + OrphanName);
            KeepPendingManifest := True;
            continue;
          end;
          if FileExists(ExpandConstant('{app}') + '\' + OrphanName) then
          begin
            if DeleteFileClearReadOnly(ExpandConstant('{app}') + '\' + OrphanName) and
               not FileExists(ExpandConstant('{app}') + '\' + OrphanName) then
            begin
              InstallLog('Removed stale payload file from a previous OMNIX: ' + OrphanName);
              PruneEmptyPayloadParents(OrphanName);
            end
            else
            begin
              InstallLog('WARNING: stale payload file could not be removed: ' + OrphanName);
              { Keep it in the pending manifest: a locked dropped
                DLL otherwise vanishes from every future manifest
                and survives all later upgrades. The next upgrade
                merges pending back and retries exactly this
                name; never append to the integrity-sealed
                manifest (that would break its seal). }
              if not AppendPendingPayloadName(OrphanName) then
                InstallLog('WARNING: pending record could not be persisted for: ' + OrphanName);
              KeepPendingManifest := True;
            end;
          end
          else if DirExists(ExpandConstant('{app}') + '\' + OrphanName) then
          begin
            { The dropped name is now a directory: neither
              deleted nor kept pending before, so it
              survived every upgrade unreported. }
            InstallLog('WARNING: stale payload name is a directory, kept: ' + OrphanName);
            if not AppendPendingPayloadName(OrphanName) then
              InstallLog('WARNING: pending record could not be persisted for: ' + OrphanName);
            KeepPendingManifest := True;
          end;
        end;
      finally
        CurrentPayloadFiles.Free;
      end;
      PreviousPayloadFiles.Free;
      PreviousPayloadFiles := nil;
      if KeepPendingManifest then
        InstallLog('Pending payload manifest kept for the next upgrade retry.')
      else
        DeleteFile(ExpandConstant('{app}') +
          '\OMNIX-payload-manifest.pending.txt');
    end;
    if FileExists(ExpandConstant('{app}') + '\classify-dev-cert.ps1') then
    begin
      { Verified: a locked stale helper used to log "Removed"
        while still on disk for uninstall to trip over. }
      if DeleteFile(ExpandConstant('{app}') + '\classify-dev-cert.ps1') and
         not FileExists(ExpandConstant('{app}') + '\classify-dev-cert.ps1') then
        InstallLog('Removed stale classify-dev-cert.ps1 from a previous OMNIX.')
      else
        InstallLog('WARNING: stale classify-dev-cert.ps1 could not be removed.');
    end;
    if FileExists(ExpandConstant('{app}') + '\dev-cert-thumbprint.txt') and
       not FileExists(ExpandConstant('{app}') + '\OMNIX.cer') then
    begin
      { Deleting the marker alone orphaned the certificate it
        identifies in CurrentUser TrustedPublisher/Root forever:
        nothing recorded the thumbprint afterwards, so uninstall
        verified clean with a dev cert still trusted. The helper
        supports the cer-missing case by marker; run it first
        and delete the marker only after verified removal. On
        failure the marker stays so uninstall can retry. }
      ResultCode := -1;
      if FileExists(ExpandConstant('{app}') + '\remove-dev-cert.ps1') then
        RunSetupPowerShell('-NoProfile -NonInteractive -File "' +
          ExpandConstant('{app}') + '\remove-dev-cert.ps1' +
          '" -InstallDir "' + AppDirForCommandLine('') + '"',
          ResultCode);
      if ResultCode = 0 then
      begin
        if DeleteFile(ExpandConstant('{app}') + '\dev-cert-thumbprint.txt') and
           not FileExists(ExpandConstant('{app}') + '\dev-cert-thumbprint.txt') then
          InstallLog('Removed orphan dev-cert marker (no OMNIX.cer beside it).')
        else
          InstallLog('WARNING: orphan dev-cert marker could not be removed.');
      end
      else
        InstallLog('WARNING: orphan dev certificate removal exit=' +
          IntToStr(ResultCode) + '; marker kept for uninstall retry.');
    end;
    { Every pending dev-cert line, not only the previous
      marker: older lines from a killed upgrade (and a pending
      file with no marker at all) were never processed here. }
    ProcessPendingDevCertLines();
    AllOk := True;
    DeploymentOk := True;
    DeploymentHelperRan := False;
    RegistrationOk := True;
    MaintenanceOk := False;
    VerifyResultCode := -1;
    InstallTrustPending := False;
    TrustResultCode := -1;

    CertPath := ExpandConstant('{app}') + '\install-vsto-trust.ps1';
    CertClassifier := '-NoProfile -NonInteractive -File "' + CertPath + '" -InstallDir "' + AppDirForCommandLine('') + '" -HostNames "';
    for I := 0 to HostList.Count - 1 do
    begin
      if I > 0 then CertClassifier := CertClassifier + ',';
      CertClassifier := CertClassifier + HostList[I];
    end;
    CertClassifier := CertClassifier + '"';
    if WizardSilent then CertClassifier := CertClassifier + ' -Silent';
    ResultCode := -1;
    if not FileExists(CertPath) then
    begin
      InstallLog('DEPLOYMENT_ERROR: install-vsto-trust.ps1 is missing.');
      DeploymentOk := False;
    end
    else if not RunSetupPowerShell(CertClassifier, ResultCode) then DeploymentOk := False
    else
    begin
      DeploymentHelperRan := True;
      if ResultCode <> 0 then DeploymentOk := False;
    end;
    TrustResultCode := ResultCode;
    { No addstore operation: Microsoft VSTOInstaller owns normal deployment trust.
      Its ClickOnce-cache deployment is NOT the registration mechanism:
      RegisterHost below writes the canonical HKCU Manifest=...|vstolocal
      entry (Microsoft's Windows-Installer deployment model), which loads
      the add-in from the install folder. A silent VSTOInstaller refusal
      (untrusted self-signed publisher, exit -1 in CI with the cert present
      in every store) must therefore not suppress registration; Office
      shows its trust prompt on first load instead. Deployment failure is
      a loud warning, registration/verification failure stays fatal. }
    if not DeploymentOk then
      InstallLog('DEPLOYMENT_WARNING: Microsoft VSTOInstaller deployment did not complete; continuing with canonical |vstolocal registration. Office may ask to trust OMNIX on first load.');

    InstallStage('VstoTrustHelperDone allOk=' + B2S(DeploymentOk) + ' exit=' + IntToStr(TrustResultCode));
    if not DeploymentOk then
    begin
      { Surface the helper's exact deployment diagnostic (VSTOInstaller exit
        code, publisher store state, VSTO event-log exception) as a stage
        marker so CI annotations show the root cause, not just exit=10. }
      DeploymentDetailRaw := '';
      { ui0937d27: follow the fallback log dir (app logs when
        LocalAppData is unusable), not localappdata only, or the
        deployment diagnostic is silently missed. }
      if not LoadStringFromFile(InstallerLogDir() + '\vsto-deployment.log', DeploymentDetailRaw) then
        LoadStringFromFile(ExpandConstant('{app}') + '\logs\vsto-deployment.log', DeploymentDetailRaw);
      if DeploymentDetailRaw <> '' then
      begin
        DeploymentDetail := Trim(DeploymentDetailRaw);
        StringChange(DeploymentDetail, #13#10, ' | ');
        StringChange(DeploymentDetail, #10, ' | ');
        StringChange(DeploymentDetail, '%', '%25');
        if Length(DeploymentDetail) > 900 then
          DeploymentDetail := Copy(DeploymentDetail, 1, 900);
        if DeploymentDetail <> '' then
          InstallStage('VstoDeploymentDetail ' + DeploymentDetail);
      end;
    end;
    { RegisterHost also removes the duplicate Addins key VSTOInstaller
      just created, so exactly one OMNIX registration per host remains. }
    SnapshotRegistrations();
    for I := 0 to HostList.Count - 1 do
      if not RegisterHost(HostList[I]) then RegistrationOk := False;
    RemoveStaleHostRegistrations();
    InstallStage('RegistrationDone registrationOk=' + B2S(RegistrationOk));

    if RegistrationOk then
      MaintenanceOk := RunRegistrationMaintenance();

    { The maintenance task is installed unconditionally (its helper
      checks the scanner script exists and ownership): the logon
      re-scan is exactly what repairs registration later, so gating it
      on registration or the immediate scan already succeeding left
      precisely the broken installs -- the ones needing repair -- with
      no repair mechanism installed or refreshed. AllOk below still
      requires the task, so a task failure on an otherwise good
      install stays a loud verification failure. }
    MaintenanceTaskInstalled := InstallMaintenanceTask();
    if not MaintenanceTaskInstalled then
      InstallLog('MAINTENANCE_ERROR: current-user re-scan task was not installed; ' +
        'registration would not be repaired at logon, so this install is not verified.');
    InstallStage('MaintenanceDone maintenanceOk=' + B2S(MaintenanceOk) + ' taskInstalled=' + B2S(MaintenanceTaskInstalled));
    if not MaintenanceOk then
    begin
      { Surface the maintenance report's Failures as a stage marker
        (same pattern as VstoDeploymentDetail): exit 10 with only
        maintenanceOk=no hid the exact failure in CI round 14. }
      DeploymentDetailRaw := '';
      if LoadStringFromFile(ExpandConstant('{localappdata}') + '\OMNIX\logs\office-registration-maintenance.json', DeploymentDetailRaw) then
      begin
        DeploymentDetail := DeploymentDetailRaw;
        I := Pos('"Failures"', DeploymentDetail);
        if I > 0 then DeploymentDetail := Copy(DeploymentDetail, I, Length(DeploymentDetail));
        StringChange(DeploymentDetail, #13#10, ' ');
        StringChange(DeploymentDetail, #10, ' ');
        StringChange(DeploymentDetail, '%', '%25');
        if Length(DeploymentDetail) > 700 then
          DeploymentDetail := Copy(DeploymentDetail, 1, 700);
        if Trim(DeploymentDetail) <> '' then
          InstallStage('MaintenanceDetail ' + Trim(DeploymentDetail));
      end;
    end;

    { AllOk must include the task: previously a failed/missing task
      helper still produced verified success (exit 0, "installed and
      registered") while logon repair silently did not exist. }
    AllOk := RegistrationOk and MaintenanceOk and MaintenanceTaskInstalled;
    if AllOk and (not VstoRestartNeeded) then
    begin
      if FileExists(ExpandConstant('{app}') + '\post-install-verify.ps1') then
      begin
        if not RunSetupPowerShell('-NoProfile -NonInteractive -File "' + ExpandConstant('{app}') +
             '\post-install-verify.ps1" -HostNames "' + HostsSummary() +
             '" -ExpectedVersion "{#MyAppVersionText}"', ResultCode) then
          ResultCode := -1;
        VerifyResultCode := ResultCode;
        InstallLog('post-install-verify exit=' + IntToStr(VerifyResultCode));
        if VerifyResultCode <> 0 then
        begin
          { Exit 21 means: payload identity and registration shape are
            correct, but a registered host did not connect in Office.
            When Microsoft deployment/trust also did not complete, the
            expected cause is a pending first-load trust prompt, not a
            broken install — report trust-pending (exit 11), never
            FAILED. Any other verify code (20 no registration, 22
            payload identity, 24 registration shape, launch failure)
            stays a hard verification failure. }
          { A missing/unlaunchable helper is a packaging failure,
            not trust-pending: only a helper that ran and refused
            (untrusted publisher) earns exit 11. }
          if (VerifyResultCode = 21) and DeploymentHelperRan and
             (not DeploymentOk) then
          begin
            InstallTrustPending := True;
            InstallLog('TRUST_PENDING: OMNIX is installed and registered; Office trust is still pending. Open Office once and choose Install when asked to trust OMNIX.');
          end
          else
            AllOk := False;
        end;
      end
      else
      begin
        InstallLog('VERIFICATION_ERROR: post-install-verify.ps1 is missing.');
        AllOk := False;
      end;
    end;

    { Stale payload: files an older version shipped that this one
      does not must not linger runnable. package.ps1 stages
      payload-manifest.txt listing exactly this payload; anything
      else in the install folder (except uninstaller + manifest
      itself) is removed. No manifest = no sweep (fail safe).
      Identity floor mirrors ManifestHasOmnixIdentity: an empty/
      corrupt/truncated manifest made $keep empty and the sweep
      deleted every payload file [Files] had just installed,
      after verification, with the helper result ignored. }
    if FileExists(ExpandConstant('{app}') + '\payload-manifest.txt') then
    begin
      if not RunSetupPowerShell('-NoProfile -NonInteractive -Command "$keep = @(Get-Content -LiteralPath ''' +
        ExpandConstant('{app}') + '\payload-manifest.txt''); if ($keep.Count -lt 12 -or $keep -notcontains ''OMNIX.Core.dll'' -or $keep -notcontains ''OMNIX-payload-manifest.txt'' -or -not ($keep -contains ''OMNIX.Excel.dll'' -or $keep -contains ''OMNIX.Word.dll'' -or $keep -contains ''OMNIX.PowerPoint.dll'' -or $keep -contains ''OMNIX.Excel.vsto'' -or $keep -contains ''OMNIX.Word.vsto'' -or $keep -contains ''OMNIX.PowerPoint.vsto'')) { Write-Output ''STALE_PAYLOAD_SWEEP_WITHHELD: payload manifest identity check failed''; exit 0 }; Get-ChildItem -LiteralPath ''' +
        ExpandConstant('{app}') + ''' -File | Where-Object { $keep -notcontains $_.Name -and $_.Name -notlike ''unins*'' -and $_.Name -ne ''payload-manifest.txt'' -and $_.Name -notlike ''*.pending.txt*'' } | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Force; Write-Output (''STALE_PAYLOAD_REMOVED: '' + $_.Name) }"',
        ResultCode) then
        InstallLog('WARNING: stale payload sweep helper did not run; stale files may remain.');
    end;

    { Verify 21 = payload identity + registration shape proven,
      host did not connect. The trust-pending branch above keeps
      registration for exactly this code; rolling it back here
      (deployment succeeded, connect failed) left files + logon
      task installed with registration deleted -- and the task
      re-registers at logon anyway. Keep registration, still
      report verification failure (exit 10). Verify only runs
      when registration/maintenance/task already passed, so 21
      cannot mask those failures. }
    if (not AllOk) and (VerifyResultCode <> 21) then
      RestoreRegistrations();
    InstallStage('PostInstallHelpersDone allOk=' + B2S(AllOk) + ' trustPending=' + B2S(InstallTrustPending) +
      ' registrationOk=' + B2S(RegistrationOk) + ' maintenanceOk=' + B2S(MaintenanceOk) +
      ' taskInstalled=' + B2S(MaintenanceTaskInstalled) + ' deploymentOk=' + B2S(DeploymentOk) +
      ' verifyExit=' + IntToStr(VerifyResultCode));
    InstallVerificationFailed := not AllOk;
    if AllOk and InstallTrustPending then
      WritePreManagedEvidence('installed_trust_pending', DeploymentOk, RegistrationOk, MaintenanceOk, TrustResultCode, VerifyResultCode)
    else if AllOk then
      WritePreManagedEvidence('installed_verified', DeploymentOk, RegistrationOk, MaintenanceOk, TrustResultCode, VerifyResultCode)
    else
      WritePreManagedEvidence('verification_failed', DeploymentOk, RegistrationOk, MaintenanceOk, TrustResultCode, VerifyResultCode);
    EvidenceFinalWritten := True;
    InstallLog('=== OMNIX install end verified=' + B2S(AllOk) + ' trustPending=' + B2S(InstallTrustPending) +
      ' deploymentOk=' + B2S(DeploymentOk) + ' restart=' + B2S(VstoRestartNeeded) + ' ===');

    if not AllOk then
      OmnixMsgBox(CustomMessage('InstallVerifyFailed') + #13#10 +
             InstallerLogDir() + '\omnix-bugs.json', mbError, MB_OK, IDOK)
    else if InstallTrustPending then
      OmnixMsgBox(CustomMessage('InstalledFor') + ' ' + HostsSummary() + #13#10#13#10 +
             CustomMessage('InstallTrustPending'), mbInformation, MB_OK, IDOK)
    else if VstoRestartNeeded then
      OmnixMsgBox(CustomMessage('InstallRestartNeeded'), mbInformation, MB_OK, IDOK)
    else if not DeploymentOk then
      OmnixMsgBox(CustomMessage('InstalledFor') + ' ' + HostsSummary() + #13#10#13#10 +
             CustomMessage('InstallFirstOpen'), mbInformation, MB_OK, IDOK)
    else
      OmnixMsgBox(CustomMessage('InstalledFor') + ' ' + HostsSummary() + #13#10#13#10 +
             CustomMessage('InstallReady'), mbInformation, MB_OK, IDOK);
  end;
end;

function InitializeUninstall(): Boolean;
begin
  { Same per-user rule as Setup: an all-users/admin-mode uninstall
    would sweep the wrong profile/HKCU/task/cert store and report
    clean while the real user's OMNIX remains (ui2107). }
  if IsAdminInstallMode then
  begin
    OmnixMsgBox(CustomMessage('AdminBlock'), mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  { Same wrong-profile sweep via run-as another account (ui2207):
    block on a positive session-user mismatch only. }
  if RunningAsDifferentAccount() then
  begin
    OmnixMsgBox(CustomMessage('DifferentAccountBlock'), mbError, MB_OK, IDOK);
    Result := False;
    exit;
  end;
  Result := not (IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or IsProcessRunning('powerpnt.exe'));
  if not Result then OmnixMsgBox(CustomMessage('CloseOfficeBeforeUninstall'), mbError, MB_OK, IDOK);
end;

{ A certificate thumbprint is the 40-char SHA-1 hex value used by
  FindByThumbprint and by the physical-store registry key name.
  The marker file is data, not code: anything else must never reach the
  certutil command line. }
function IsHexThumbprint(const S: String): Boolean;
var I: Integer;
begin
  Result := (Length(S) = 40);
  if not Result then exit;
  for I := 1 to Length(S) do
    if Pos(Uppercase(Copy(S, I, 1)), '0123456789ABCDEF') = 0 then
    begin
      Result := False;
      exit;
    end;
end;

{ Development-certificate cleanup. package.ps1 stages
  dev-cert-thumbprint.txt only when the bundled OMNIX.cer is a self-signed
  development certificate (classify-dev-cert.ps1); a CA/production
  publisher certificate never gets a marker and is never removed.
  PR209 windows-smoke proved the old shape broken: fire-and-forget
  certutil through a cmd shell, exit code logged but the store never read
  back, and the certificate survived in CurrentUser TrustedPublisher.
  The staged remove-dev-cert.ps1 helper now removes the exact thumbprint
  via the X509Store API from the physical CurrentUser .Default
  TrustedPublisher + Root stores only (logical CurrentUser stores inherit
  LocalMachine copies, which a per-user uninstaller must never try to
  remove; never My, never a foreign certificate), verifies physical
  absence by reopening each .Default store, and exits nonzero if the owned
  certificate remains. It runs in usUninstall AFTER the Microsoft
  VSTOInstaller deployment removal, isolated in try/except, so it can
  never block the rest of uninstall -- including silent uninstall, which
  takes this exact same path with no prompt anywhere. Order is load
  bearing (PR209 bec20c4): the smoke harness seeds only CurrentUser
  TrustedPublisher, yet the certificate was present in CurrentUser Root
  after uninstall, proving the ClickOnce/VSTO trust machinery writes the
  current-user stores during deployment handling. Removing the
  certificate before VSTOInstaller /Uninstall re-validates the signed
  manifests therefore lets that machinery re-add it after the verified
  removal; cert cleanup must be the last trust-store writer. If the helper
  file itself is missing (partial install), fall back to certutil.exe by
  absolute system path with -Silent: no cmd shell, no PATH lookup, no
  quoting layer around the validated hex thumbprint. }
procedure RemoveDevCertificate();
var
  ResultCode: Integer;
  CertHelper, CertMarker, DevThumbprintText: String;
  PendingThumbprint: String;
  PendingLines: TStringList;
  PendingIndex: Integer;
  DevThumbprintRaw: AnsiString;
begin
  try
    CertHelper := ExpandConstant('{app}') + '\remove-dev-cert.ps1';
    { Capture the marker thumbprint before the app folder is swept so final
      verification can check the certificate store itself. }
    CertMarker := ExpandConstant('{app}') + '\dev-cert-thumbprint.txt';
    if FileExists(CertMarker) and
       LoadStringFromFile(CertMarker, DevThumbprintRaw) then
    begin
      DevThumbprintText := Trim(DevThumbprintRaw);
      StringChange(DevThumbprintText, ' ', '');
      if IsHexThumbprint(DevThumbprintText) then
        DevCertThumbprintForVerify := DevThumbprintText;
    end;
    { Rotated-certificate retry: an earlier upgrade recorded
      the previous dev thumbprint pending when its removal
      could not be verified. It is a different certificate
      from the current marker's (the helper owns that one);
      remove exactly the validated pending thumbprint and
      warn if it remains, so uninstall never reports clean
      over a stranded trusted dev certificate. }
    { The pending record is a LIST (killed-upgrade merge): every
      line is a rotated certificate to remove, not one Trim of
      the whole file (multi-line failed IsHexThumbprint and was
      silently ignored). }
    PendingLines := TStringList.Create;
    try
      LoadLinesWithBak(ExpandConstant('{app}') +
        '\dev-cert-thumbprint.pending.txt', PendingLines);
      for PendingIndex := 0 to PendingLines.Count - 1 do
      begin
      PendingThumbprint := Trim(PendingLines[PendingIndex]);
      StringChange(PendingThumbprint, ' ', '');
      if IsHexThumbprint(PendingThumbprint) and
         (CompareText(PendingThumbprint,
            DevCertThumbprintForVerify) <> 0) then
      begin
        { Identity-checked helper removal, never raw certutil:
          the pending file is user-writable; any planted hex
          thumbprint used to delete that CurrentUser
          TrustedPublisher/Root certificate unchecked. }
        ResultCode := -1;
        if FileExists(CertHelper) then
          RunSetupPowerShell('-NoProfile -NonInteractive -File "' +
            CertHelper + '" -InstallDir "' +
            AppDirForCommandLine('') + '" -Thumbprint ' +
            PendingThumbprint, ResultCode);
        InstallLog('Pending rotated dev certificate removal helper exit=' +
          IntToStr(ResultCode));
        if RegKeyExists(HKCU,
             'Software\Microsoft\SystemCertificates\' +
             TrustedPubStore + '\Certificates\' +
             PendingThumbprint) or
           RegKeyExists(HKCU,
             'Software\Microsoft\SystemCertificates\' +
             RootStore + '\Certificates\' + PendingThumbprint) then
          UninstallWarn('UNINSTALL_WARNING: rotated development certificate still present in CurrentUser certificate store.');
      end;
      end;
    finally
      PendingLines.Free;
    end;
    if FileExists(CertHelper) then
    begin
      RunSetupPowerShell('-NoProfile -NonInteractive -File "' + CertHelper +
        '" -InstallDir "' + AppDirForCommandLine('') + '"', ResultCode);
      if ResultCode = 0 then
        exit;
      { Helper ran and failed: NEVER fall through to certutil deletion.
        Exit 10 also means identity mismatch / invalid marker, where the
        helper deliberately touched no store; deleting by the marker
        thumbprint here would defeat that identity check and let a
        tampered marker in the user-writable install folder delete an
        arbitrary CurrentUser TrustedPublisher/Root certificate. The
        helper already tries certutil per store internally before
        reporting still-present, so nothing is lost by stopping here.
        The direct certutil path below is only for a MISSING helper
        (partial install), where no identity check could run at all. }
      if ResultCode = 10 then
        UninstallWarn('UNINSTALL_WARNING: development certificate identity check failed (exit 10); no certificate store was touched.')
      else
        UninstallWarn('UNINSTALL_WARNING: development certificate removal helper exit=' + IntToStr(ResultCode) +
          '; see DEV_CERT_REMOVAL lines above. No fallback deletion: a failed identity check must not be bypassed.');
      { A remaining development certificate is residue too: never a
        silent success (silent uninstall suppresses the box). }
      OmnixMsgBox(CustomMessage('CertResidue'),
        mbError, MB_OK, IDOK);
      exit;
    end
    else
      InstallLog('remove-dev-cert.ps1 missing; checking dev-cert marker for direct certutil removal.');
    CertMarker := ExpandConstant('{app}') + '\dev-cert-thumbprint.txt';
    { Marker absent is the production-certificate case the helper
      treats as clean (skipped=no-dev-cert-marker); warning here
      manufactured a false residue report on broken installs
      (ui2207). Warn only when a marker exists but is unusable. }
    if not FileExists(CertMarker) then
    begin
      InstallLog('Dev certificate cleanup skipped: no dev-cert marker (production certificate or already removed).');
      exit;
    end;
    DevThumbprintRaw := '';
    DevThumbprintText := '';
    if FileExists(CertMarker) and LoadStringFromFile(CertMarker, DevThumbprintRaw) then
    begin
      DevThumbprintText := Trim(DevThumbprintRaw);
      StringChange(DevThumbprintText, ' ', '');
      if IsHexThumbprint(DevThumbprintText) then
      begin
        DevCertThumbprintForVerify := DevThumbprintText;
        { Verified fallback: launch result + exit codes were
          ignored and nothing read the store back, so a failed
          certutil left the dev certificate while the residue
          report never named it. Read back the physical
          CurrentUser store keys and warn specifically. }
        if not RunBoundedTool(ExpandConstant('{sys}') + '\certutil.exe',
          '-f -user -Silent -delstore ' + TrustedPubStore + ' ' + DevThumbprintText,
          60000, ResultCode) then
          ResultCode := -1;
        InstallLog('Dev certificate removal CurrentUser\' + TrustedPubStore + ' exit=' + IntToStr(ResultCode));
        if not RunBoundedTool(ExpandConstant('{sys}') + '\certutil.exe',
          '-f -user -Silent -delstore ' + RootStore + ' ' + DevThumbprintText,
          60000, ResultCode) then
          ResultCode := -1;
        InstallLog('Dev certificate removal CurrentUser\' + RootStore + ' exit=' + IntToStr(ResultCode));
        { Read back per store: a delstore exit code alone cannot
          distinguish removed from never-present, and an unchecked
          failure left the certificate with no residue warning
          (ui2107). -store with a thumbprint exits 0 only when the
          certificate is still there. }
        if not RunBoundedTool(ExpandConstant('{sys}') + '\certutil.exe',
          '-user -Silent -store ' + TrustedPubStore + ' ' + DevThumbprintText,
          60000, ResultCode) then ResultCode := -1;
        if ResultCode = 0 then
        begin
          UninstallWarn('UNINSTALL_WARNING: development certificate remains in CurrentUser\' + TrustedPubStore + ' (thumbprint ' + DevThumbprintText + ').');
          OmnixMsgBox(CustomMessage('CertResidue'), mbError, MB_OK, IDOK);
        end;
        if not RunBoundedTool(ExpandConstant('{sys}') + '\certutil.exe',
          '-user -Silent -store ' + RootStore + ' ' + DevThumbprintText,
          60000, ResultCode) then ResultCode := -1;
        if ResultCode = 0 then
        begin
          UninstallWarn('UNINSTALL_WARNING: development certificate remains in CurrentUser\' + RootStore + ' (thumbprint ' + DevThumbprintText + ').');
          OmnixMsgBox(CustomMessage('CertResidue'), mbError, MB_OK, IDOK);
        end;
        if RegKeyExists(HKCU, 'Software\Microsoft\SystemCertificates\' +
             TrustedPubStore + '\Certificates\' + DevThumbprintText) or
           RegKeyExists(HKCU, 'Software\Microsoft\SystemCertificates\' +
             RootStore + '\Certificates\' + DevThumbprintText) then
          UninstallWarn('UNINSTALL_WARNING: development certificate ' +
            'still present in CurrentUser certificate store after ' +
            'certutil fallback removal.');
      end
      else
        UninstallWarn('UNINSTALL_WARNING: dev-cert-thumbprint.txt did not contain a valid hex thumbprint; no certificate store was touched.');
    end
    else
      UninstallWarn('UNINSTALL_WARNING: dev-cert-thumbprint.txt present but unreadable; certificate stores were not checked.');
  except
    UninstallWarn('UNINSTALL_WARNING: development certificate cleanup error: ' + GetExceptionMessage);
  end;
end;

{ Link-safe tree removal. A swept OMNIX folder (or a child) can be a
  junction/symlink -- e.g. the user syncs AppData OMNIX into OneDrive
  or Documents. Recursive deletion must remove the LINK, never recurse
  through it into the target, or uninstall deletes the user's own
  documents. FILE_ATTRIBUTE_REPARSE_POINT = 1024, DIRECTORY = 16
  (TFindRec.Attributes mirrors WIN32_FIND_DATA.dwFileAttributes). }
function TreeHasReparsePoint(const Path: String; const Depth: Integer): Boolean;
var
  FindRec: TFindRec;
begin
  Result := True;
  if Depth > 192 then exit;
  if PathIsReparsePoint(Path) then exit;
  Result := False;
  if FindFirst(Path + '\*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
        begin
          if (FindRec.Attributes and 1024) <> 0 then
          begin
            Result := True;
            exit;
          end;
          if ((FindRec.Attributes and 16) <> 0) and
             TreeHasReparsePoint(Path + '\' + FindRec.Name, Depth + 1) then
          begin
            Result := True;
            exit;
          end;
        end;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ Removing a junction/symlink removes only the link: the target
  tree (e.g. LocalAppData OMNIX synced into OneDrive) still holds
  settings/API keys/history, yet uninstall reported complete.
  Record the exact link path as residue for the final report --
  never InstallLog here, it would recreate the swept log folder,
  and never recurse into the target (user documents). }
procedure NoteJunctionResidue(const Path: String);
begin
  if Pos(Path, JunctionResidueText) = 0 then
    JunctionResidueText := JunctionResidueText +
      '- junction/symlink removed, target data may remain: ' +
      Path + #13#10;
end;

function DeleteTreeNoFollow(const Path: String; const Depth: Integer): Boolean;
var
  FindRec: TFindRec;
  Names: TStringList;
  I: Integer;
  Child: String;
begin
  Result := False;
  if Depth > 192 then exit;
  if not PathEntryExists(Path) then
  begin
    Result := True;
    exit;
  end;
  if PathIsReparsePoint(Path) then
  begin
    { Remove the link itself only: RemoveDir on a junction and
      DeleteFile on a file symlink never touch the target. }
    NoteJunctionResidue(Path);
    RemoveDir(Path);
    if PathEntryExists(Path) then DeleteFile(Path);
    Result := not PathEntryExists(Path);
    exit;
  end;
  if not DirExists(Path) then
  begin
    { Swept root is a FILE (e.g. LocalAppData\OMNIX as a file):
      RemoveDir/DelTree could never remove it. }
    Result := DeleteFileClearReadOnly(Path);
    exit;
  end;
  Names := TStringList.Create;
  try
    if FindFirst(Path + '\*', FindRec) then
    begin
      try
        repeat
          if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
            Names.Add(FindRec.Name);
        until not FindNext(FindRec);
      finally
        FindClose(FindRec);
      end;
    end;
    for I := 0 to Names.Count - 1 do
    begin
      Child := Path + '\' + Names[I];
      if PathIsReparsePoint(Child) then
      begin
        NoteJunctionResidue(Child);
        RemoveDir(Child);
        if PathEntryExists(Child) then DeleteFile(Child);
      end
      else if DirExists(Child) then
        DeleteTreeNoFollow(Child, Depth + 1)
      else
        DeleteFileClearReadOnly(Child);
    end;
  finally
    Names.Free;
  end;
  RemoveDir(Path);
  Result := not PathEntryExists(Path);
end;

{ Environment-derived sweep bases (TEMP/TMP/USERPROFILE) were
  trusted on a non-empty check alone: a relative TEMP resolves
  against the uninstaller's current directory and TEMP=C:\ made
  the sweep recursively delete an unrelated root OMNIX tree.
  Only a rooted drive/UNC path with at least one real component
  below the root (or below the UNC share), no '..' component and
  no unexpanded %VAR% may be swept; anything else is reported as
  residue instead of deleted. }
function SafeEnvSweepBase(const Base: String): Boolean;
var
  S: String;
  I, Slashes: Integer;
begin
  Result := False;
  S := Trim(Base);
  { Forward-slash bases (TEMP=C:/Users/.../Temp, the form
    Path.GetTempPath returns verbatim and Win32 accepts)
    failed the drive/UNC checks below, leaving the temp
    OMNIX tree unswept: normalize separators first, the
    way the C# AppDataPaths canonical form does. }
  StringChange(S, '/', '\');
  if (S = '') or (Pos('%', S) > 0) then exit;
  if Pos('\..\', '\' + S + '\') > 0 then exit;
  { Same Win32 trailing-dot/space stripping: TEMP=C:\Temp\.. \.. \Windows
    passed the substring checks while the sweep targeted
    C:\Windows\OMNIX. Any component ending in a dot or space
    is not the folder it names. }
  if (Pos('.\', S) > 0) or (Pos(' \', S) > 0) or
     (S[Length(S)] = '.') then exit;
  { A '.' component collapses to the parent: C:\. and
    \\server\share\. are the root/share root in disguise, and
    the extended/device prefixes \\?\C:\ / \\.\C:\ reach the
    drive root while looking like a deep UNC path. }
  if Pos('\.\', '\' + S + '\') > 0 then exit;
  if (Copy(S, 1, 4) = '\\?\') or (Copy(S, 1, 4) = '\\.\') then exit;
  { A junctioned base OR ancestor (TEMP itself a link, or
    TEMP=C:\link\Temp with link -> Documents) passes every
    string check while the sweep deletes through the link into
    an unrelated tree: never sweep through a reparse point. }
  if AncestorIsReparsePoint(S) then exit;
  { Trailing slashes are not components: \\server\share\ has
    four slashes but nothing below the share. }
  while (Length(S) > 1) and (S[Length(S)] = '\') do
    S := Copy(S, 1, Length(S) - 1);
  if (Length(S) >= 2) and (Copy(S, 1, 2) = '\\') then
  begin
    { UNC: require \\server\share\component }
    Slashes := 0;
    for I := 1 to Length(S) do
      if S[I] = '\' then Slashes := Slashes + 1;
    Result := Slashes >= 4;
    exit;
  end;
  { Drive-rooted with a component below the root: C:\Temp, not
    C:, C:\ or a relative path. }
  Result := (Length(S) > 3) and (S[2] = ':') and (S[3] = '\');
end;

function RemoveTreeWithRetry(Path: String): Boolean;
var
  Attempt: Integer;
begin
  { Fail closed on anything that is not a fully rooted path below a
    drive/UNC root: an empty or root-relative value (undefined TEMP,
    TMP='\') must never become a recursive delete of '\OMNIX' or a
    drive root. Callers surface False as residue. }
  Path := Trim(Path);
  if (Length(Path) < 4) or
     ((Pos(':\', Path) <> 2) and (Copy(Path, 1, 2) <> '\\')) then
  begin
    Result := False;
    exit;
  end;
  Result := True;
  for Attempt := 1 to 5 do
  begin
    if not PathEntryExists(Path) then exit;
    { DelTree (fast, clears read-only) only when no link hides in the
      tree; otherwise the link-safe walk above. }
    if (not DirExists(Path)) or TreeHasReparsePoint(Path, 0) then
      DeleteTreeNoFollow(Path, 0)
    else
      DelTree(Path, True, True, True);
    if not PathEntryExists(Path) then exit;
    Sleep(400);
  end;
  Result := not PathEntryExists(Path);
  { No InstallLog here: logging would recreate LocalAppData OMNIX logs
    after the sweep. The caller surfaces any residue to the user
    instead of silently reporting a complete uninstall. }
end;

{ VSTO inclusion-list trust entries (HKCU Software Microsoft VSTO
  Security Inclusion) are normally removed by VSTOInstaller through
  the trust helper. When that helper or a manifest is missing the
  entries survived with only a warning. This direct sweep is the
  fallback: an entry is ours only when its Url names an OMNIX host
  deployment manifest. Quiet scan mode serves final verification
  (no logging there: it would recreate the swept log folder). }
function OwnInclusionUrl(const Url: String): Boolean;
var
  Hosts: array[0..2] of String;
  I: Integer;
  Candidate, Expected: String;
begin
  Result := False;
  Candidate := Url;
  if CompareText(Copy(Candidate, Length(Candidate) - 9, 10),
       '|vstolocal') = 0 then
    Candidate := Copy(Candidate, 1, Length(Candidate) - 10);
  Hosts[0] := 'Excel'; Hosts[1] := 'Word'; Hosts[2] := 'PowerPoint';
  for I := 0 to 2 do
  begin
    Expected := ManifestUri(Hosts[I]);
    Expected := Copy(Expected, 1, Length(Expected) - 10);
    if CompareText(Candidate, Expected) = 0 then
    begin
      Result := True;
      exit;
    end;
    Expected := ManifestUriEncoded(Hosts[I]);
    Expected := Copy(Expected, 1, Length(Expected) - 10);
    if CompareText(Candidate, Expected) = 0 then
    begin
      Result := True;
      exit;
    end;
    Expected := ManifestFilePath(Hosts[I]);
    StringChange(Expected, '\', '/');
    Expected := ManifestUriPrefix(Expected) + Expected;
    if CompareText(Candidate, Expected) = 0 then
    begin
      Result := True;
      exit;
    end;
  end;
end;

function VstoInclusionEntries(const DeleteThem: Boolean): Integer;
var
  Names: TArrayOfString;
  I: Integer;
  Key, Url: String;
begin
  Result := 0;
  if not RegGetSubkeyNames(HKCU,
       'Software\Microsoft\VSTO\Security\Inclusion', Names) then
  begin
    { An existing inclusion root that could not be enumerated
      (enumeration failed) is
      unknown residue, not zero entries: returning 0 made both the
      delete fallback and final verification claim clean. }
    if RegKeyExists(HKCU, 'Software\Microsoft\VSTO\Security\Inclusion') then
      Result := 1;
    exit;
  end;
  for I := 0 to GetArrayLength(Names) - 1 do
  begin
    Key := 'Software\Microsoft\VSTO\Security\Inclusion\' + Names[I];
    Url := '';
    if (not RegQueryStringValue(HKCU, Key, 'Url', Url)) and
       RegValueExists(HKCU, Key, 'Url') then
    begin
      { Url exists but is unreadable as a string (non-string
        type, ACL): ownership is unknown, not absent. Counting
        it as zero let final verification certify a clean
        uninstall while a trust entry remained; never delete
        on empty evidence either. }
      Result := Result + 1;
      continue;
    end;
    if (Pos('OMNIX.EXCEL.VSTO', Uppercase(Url)) > 0) or
       (Pos('OMNIX.WORD.VSTO', Uppercase(Url)) > 0) or
       (Pos('OMNIX.POWERPOINT.VSTO', Uppercase(Url)) > 0) then
    begin
      { Substring ownership deleted ANOTHER installation's trust
        entry. Only this installation's manifest URI forms (with
        or without |vstolocal) are ours; an OMNIX-shaped Url
        pointing elsewhere is preserved, never counted as our
        residue. }
      if not OwnInclusionUrl(Url) then
      begin
        if DeleteThem then
          InstallLog('preserved VSTO inclusion entry owned by ' +
            'another installation: HKCU\' + Key);
        continue;
      end;
      if DeleteThem then
      begin
        DeleteRegKeyVerified(Key);
        if not RegKeyExists(HKCU, Key) then
          InstallLog('Removed VSTO inclusion entry: HKCU\' + Key);
      end;
      if RegKeyExists(HKCU, Key) then
        Result := Result + 1;
    end;
  end;
end;

{ Final read-back verification. Anything still present -- or any warning
  accumulated during uninstall -- is reported to the user and written to
  a residue report on the Desktop, OUTSIDE every swept folder, instead of
  vanishing with the deleted logs. No InstallLog here: it would recreate
  the LocalAppData OMNIX tree just swept. }
{ Start Menu sweep: delete ONLY the two shortcuts Setup created
  ([Icons]), in the group actually recorded at install (a custom
  /GROUP= group was neither swept nor verified), the default
  per-user group, and the common-programs group a legacy/admin
  install may have left. The folder itself goes only when empty:
  recursively deleting it took user-added files with it, while
  never checking common-programs reported a false-clean
  uninstall. Returns True when no OMNIX shortcut remains. }
function RemoveStartMenuShortcuts(const GroupDir: String): Boolean;
var
  Names: array[0..1] of String;
  I: Integer;
begin
  Names[0] := 'Rescan Office Integration.lnk';
  Names[1] := 'Uninstall OMNIX.lnk';
  Result := True;
  if GroupDir = '' then exit;
  for I := 0 to 1 do
    if PathEntryExists(GroupDir + '\' + Names[I]) then
    begin
      DeleteFile(GroupDir + '\' + Names[I]);
      if PathEntryExists(GroupDir + '\' + Names[I]) then
        Result := False;
    end;
  { RemoveDir fails on a non-empty folder: user files keep it. }
  RemoveDir(GroupDir);
end;

function StartMenuShortcutRemains(const GroupDir: String): Boolean;
begin
  Result := (GroupDir <> '') and
    (PathEntryExists(GroupDir + '\Rescan Office Integration.lnk') or
     PathEntryExists(GroupDir + '\Uninstall OMNIX.lnk'));
end;

{ An EMPTY group folder Setup created that RemoveDir could not
  remove (locked/read-only) is residue; a folder holding user
  files is the user's and stays unreported. }
function EmptyStartMenuGroupRemains(const GroupDir: String): Boolean;
var
  FindRec: TFindRec;
begin
  Result := False;
  if (GroupDir = '') or not DirExists(GroupDir) then exit;
  if StartMenuShortcutRemains(GroupDir) then exit;
  Result := True;
  if FindFirst(GroupDir + '\*', FindRec) then
  begin
    try
      repeat
        if (FindRec.Name <> '.') and (FindRec.Name <> '..') then
          Result := False;
      until not FindNext(FindRec);
    finally
      FindClose(FindRec);
    end;
  end;
end;

{ ClickOnce cache residue: install ran VSTOInstaller, which
  deployed into LocalAppData Apps\2.0. Final verification never
  probed that cache, so a helper exit 0 with a surviving
  deployment still reported a clean uninstall. A cached
  OMNIX.<Host>.vsto deployment manifest is ours only when its
  content references this installation's manifest path/URI
  (another installation's cache deployment is preserved and
  uncounted, like inclusion entries); an unreadable/empty
  manifest is unknown residue, never absent. Report only:
  the cache is shared and VSTOInstaller owns its layout. }
function ClickOnceResidueInDir(const Dir: String;
  const Depth: Integer): Integer;
var
  FindRec: TFindRec;
  UpperName, Content: String;
  Raw: AnsiString;
  Hosts: array[0..2] of String;
  I: Integer;
  Own: Boolean;
begin
  Result := 0;
  if (Depth > 6) or not DirExists(Dir) then exit;
  if not FindFirst(Dir + '\*', FindRec) then exit;
  try
    repeat
      if (FindRec.Name = '.') or (FindRec.Name = '..') then
        continue;
      if ((FindRec.Attributes and 16) <> 0) and
         ((FindRec.Attributes and 1024) = 0) then
        Result := Result + ClickOnceResidueInDir(
          Dir + '\' + FindRec.Name, Depth + 1)
      else if (FindRec.Attributes and 16) = 0 then
      begin
        UpperName := Uppercase(FindRec.Name);
        if (UpperName = 'OMNIX.EXCEL.VSTO') or
           (UpperName = 'OMNIX.WORD.VSTO') or
           (UpperName = 'OMNIX.POWERPOINT.VSTO') then
        begin
          Own := False;
          Content := '';
          if LoadStringFromFile(Dir + '\' + FindRec.Name, Raw) then
            Content := Uppercase(Raw);
          { A UTF-16 manifest has a NUL after every ASCII char:
            nothing matched and it read as another install's. }
          StringChange(Content, #0, '');
          Hosts[0] := 'Excel';
          Hosts[1] := 'Word';
          Hosts[2] := 'PowerPoint';
          for I := 0 to 2 do
          begin
            if Pos(Uppercase(ManifestFilePath(Hosts[I])),
                 Content) > 0 then
              Own := True;
            if Pos(Uppercase(ManifestUri(Hosts[I])),
                 Content) > 0 then
              Own := True;
            if Pos(Uppercase(ManifestUriEncoded(Hosts[I])),
                 Content) > 0 then
              Own := True;
            { relative-codebase cache manifest: as shipped, the
              deployment manifest references its application
              manifest relatively and carries no absolute install
              path, so the cached copy matched no own-path form
              and was skipped as another installation's -- a
              surviving own deployment reported clean. Identity
              name present with NO absolute reference at all
              (no file:// URI, no drive path, no UNC) cannot be
              proven another installation's: unknown residue,
              counted like the empty manifest. An explicit
              absolute path that is not ours stays uncounted. }
            if (Pos('OMNIX.' + Uppercase(Hosts[I]), Content) > 0) and
               (Pos('FILE://', Content) = 0) and
               (Pos(':\', Content) = 0) and
               (Pos('\\', Content) = 0) then
              Own := True;
          end;
          if Own or (Content = '') then
            Result := Result + 1;
        end;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

function ClickOnceOmnixResidue(): Integer;
begin
  Result := ClickOnceResidueInDir(
    ExpandConstant('{localappdata}') + '\Apps\2.0', 0);
  if (ExpandConstant('{%USERPROFILE}') <> '') and
     (CompareText(ExpandConstant('{%USERPROFILE}') +
        '\AppData\Local\Apps\2.0',
        ExpandConstant('{localappdata}') + '\Apps\2.0') <> 0) then
    Result := Result + ClickOnceResidueInDir(
      ExpandConstant('{%USERPROFILE}') +
      '\AppData\Local\Apps\2.0', 0);
end;

procedure VerifyUninstallComplete();
var
  Residue, ReportPath, TempDir, TmpDir, RootKey: String;
  FindRec2: TFindRec;
  Hosts: array[0..2] of String;
  Names: TArrayOfString;
  I, J, K, TaskResultCode: Integer;
begin
  Residue := '';
  if PathEntryExists(ExpandConstant('{app}')) then
    Residue := Residue + '- install folder remains: ' + ExpandConstant('{app}') + #13#10;
  if PathEntryExists(ExpandConstant('{localappdata}') + '\OMNIX') then
    Residue := Residue + '- LocalAppData OMNIX remains (settings/logs/history may remain)' + #13#10;
  if PathEntryExists(ExpandConstant('{userappdata}') + '\OMNIX') then
    Residue := Residue + '- Roaming OMNIX remains (learning/skills may remain)' + #13#10;
  { Runtime fallback trees (known folder empty/redirected:
    USERPROFILE AppData Local/Roaming OMNIX) differ from the
    Inno constants then and were never probed: settings with
    DPAPI keys survived a clean-exit uninstall. }
  if (ExpandConstant('{%USERPROFILE}') <> '') and
     (CompareText(ExpandConstant('{%USERPROFILE}') +
        '\AppData\Local\OMNIX',
        ExpandConstant('{localappdata}') + '\OMNIX') <> 0) and
     PathEntryExists(ExpandConstant('{%USERPROFILE}') +
        '\AppData\Local\OMNIX') then
    Residue := Residue + '- fallback LocalAppData OMNIX remains' + #13#10;
  if (ExpandConstant('{%USERPROFILE}') <> '') and
     (CompareText(ExpandConstant('{%USERPROFILE}') +
        '\AppData\Roaming\OMNIX',
        ExpandConstant('{userappdata}') + '\OMNIX') <> 0) and
     PathEntryExists(ExpandConstant('{%USERPROFILE}') +
        '\AppData\Roaming\OMNIX') then
    Residue := Residue + '- fallback Roaming OMNIX remains' + #13#10;
  if StartMenuShortcutRemains(ExpandConstant('{group}')) or
     StartMenuShortcutRemains(ExpandConstant('{userprograms}') + '\OMNIX') or
     StartMenuShortcutRemains(ExpandConstant('{commonprograms}') + '\OMNIX') then
    Residue := Residue + '- Start Menu OMNIX shortcut remains' + #13#10;
  if PathEntryExists(ExpandConstant('{userprograms}') + '\OMNIX') then
    Residue := Residue + '- Start Menu OMNIX group remains' + #13#10;
  { Path.GetTempPath falls back to the user profile when TMP/TEMP are
    unset, so captures can live in the profile OMNIX tree. }
  if (UserProfilePath() <> '') and DirExists(UserProfilePath() + '\OMNIX') then
    Residue := Residue + '- user-profile OMNIX folder remains (captures/cache may remain)' + #13#10;
  { TEMP/TMP capture trees, with the same empty-value guard as the
    sweep: an undefined variable must not become a root-relative check. }
  TempDir := ExpandConstant('{%TEMP}');
  if (TempDir <> '') and DirExists(TempDir + '\OMNIX') then
    Residue := Residue + '- TEMP OMNIX folder remains (screenshots/cache may remain)' + #13#10;
  if (TempDir <> '') and DirExists(TempDir + '\OMNIX-Update') then
    Residue := Residue + '- TEMP OMNIX-Update folder remains (downloaded update installer)' + #13#10;
  TmpDir := ExpandConstant('{%TMP}');
  if (TmpDir <> '') and (CompareText(TmpDir, TempDir) <> 0) and
     DirExists(TmpDir + '\OMNIX') then
    Residue := Residue + '- TMP OMNIX folder remains (screenshots/cache may remain)' + #13#10;
  if (TmpDir <> '') and (CompareText(TmpDir, TempDir) <> 0) and
     DirExists(TmpDir + '\OMNIX-Update') then
    Residue := Residue + '- TMP OMNIX-Update folder remains (downloaded update installer)' + #13#10;
  if EmptyStartMenuGroupRemains(ExpandConstant('{group}')) or
     EmptyStartMenuGroupRemains(ExpandConstant('{userprograms}') + '\OMNIX') or
     EmptyStartMenuGroupRemains(ExpandConstant('{commonprograms}') + '\OMNIX') then
    Residue := Residue + '- empty Start Menu group remains' + #13#10;
  if RegKeyExists(HKCU, 'Software\OMNIX') then
    Residue := Residue + '- registry key remains: HKCU\Software\OMNIX' + #13#10;
  { Verification only reports, never deletes: an unsafe base must
    not hide a remaining tree behind a clean report. }
  if (ExpandConstant('{%TEMP}') <> '') and
     PathEntryExists(ExpandConstant('{%TEMP}') + '\OMNIX') then
    Residue := Residue + '- TEMP OMNIX tree remains' + #13#10;
  if (ExpandConstant('{%TMP}') <> '') and
     PathEntryExists(ExpandConstant('{%TMP}') + '\OMNIX') then
    Residue := Residue + '- TMP OMNIX tree remains' + #13#10;
  if (ExpandConstant('{%TEMP}') = '') and (ExpandConstant('{%TMP}') = '') and
     (ExpandConstant('{%USERPROFILE}') <> '') and
     PathEntryExists(ExpandConstant('{%USERPROFILE}') + '\OMNIX') then
    Residue := Residue + '- USERPROFILE OMNIX temp tree remains' + #13#10;
  if VstoInclusionEntries(False) > 0 then
    Residue := Residue + '- VSTO inclusion-list trust entry remains' + #13#10;
  if ClickOnceOmnixResidue() > 0 then
    Residue := Residue + '- ClickOnce cache OMNIX deployment remains (LocalAppData Apps\2.0)' + #13#10;
  { The scheduled task was never probed here: a surviving
    logon task passed as a clean uninstall. }
  if (not MaintenanceTaskKeptForOtherInstall) and
     RegKeyExists(HKLM, 'SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree\' + MaintenanceTaskName) then
    Residue := Residue + '- maintenance task remains: ' + MaintenanceTaskName + #13#10;
  if (DevCertThumbprintForVerify <> '') and
     (RegKeyExists(HKCU, 'Software\Microsoft\SystemCertificates\' +
        TrustedPubStore + '\Certificates\' +
        DevCertThumbprintForVerify) or
      RegKeyExists(HKCU, 'Software\Microsoft\SystemCertificates\' +
        RootStore + '\Certificates\' +
        DevCertThumbprintForVerify)) then
    Residue := Residue + '- development certificate remains in ' +
      'CurrentUser certificate store' + #13#10;
  Hosts[0] := 'Excel'; Hosts[1] := 'Word'; Hosts[2] := 'PowerPoint';
  for I := 0 to 2 do
  begin
    if RegKeyExists(HKCU, Format(CanonicalRegAddinsFmt, [Hosts[I]])) then
      Residue := Residue + '- ' + Hosts[I] + ' OMNIX add-in registration remains' + #13#10;
    if RegKeyExists(HKCU, Format(LegacyRegAddinsFmt, ['16.0', Hosts[I]])) or
       RegKeyExists(HKCU, Format(LegacyRegAddinsFmt, ['15.0', Hosts[I]])) then
      Residue := Residue + '- ' + Hosts[I] + ' legacy OMNIX registration remains' + #13#10;
    { Owned duplicate keys under every per-user Addins root (canonical,
      legacy, WOW6432Node): checking only canonical/legacy OMNIX let a
      surviving OMNIX.<Host> duplicate pass as a complete uninstall.
      Foreign OMNIX-prefixed keys are not ours and are not residue.
      An existing root that cannot be enumerated is unknown residue,
      never absence. }
    for K := 0 to 3 do
    begin
      if K = 0 then RootKey := 'Software\Microsoft\Office\' + Hosts[I] + '\Addins'
      else if K = 1 then RootKey := 'Software\Microsoft\Office\16.0\' + Hosts[I] + '\Addins'
      else if K = 2 then RootKey := 'Software\Microsoft\Office\15.0\' + Hosts[I] + '\Addins'
      else RootKey := 'Software\WOW6432Node\Microsoft\Office\' + Hosts[I] + '\Addins';
      if RegGetSubkeyNames(HKCU, RootKey, Names) then
      begin
        for J := 0 to GetArrayLength(Names) - 1 do
          if IsOwnedDuplicateAddinKey(Hosts[I], RootKey, Names[J]) then
            Residue := Residue + '- ' + Hosts[I] + ' duplicate OMNIX add-in registration remains: HKCU\' + RootKey + '\' + Names[J] + #13#10;
      end
      else if RegKeyExists(HKCU, RootKey) then
        Residue := Residue + '- ' + Hosts[I] + ' duplicate OMNIX add-in registration remains: enumeration failed for HKCU\' + RootKey + #13#10;
    end;
    if RegKeyExists(HKCU, 'Software\WOW6432Node\Microsoft\Office\' +
         Hosts[I] + '\Addins\OMNIX') or
       RegKeyExists(HKCU, 'Software\WOW6432Node\Microsoft\Office\' +
         Hosts[I] + '\Addins\OMNIX.' + Hosts[I]) then
      Residue := Residue + '- ' + Hosts[I] + ' WOW6432Node OMNIX registration remains' + #13#10;
    { All-users (HKLM, both views) OMNIX registration loads beside
      the per-user key and survives this uninstall: verification
      probed HKCU only, so the add-in still loading for everyone
      reported a clean uninstall. Report only -- this per-user
      uninstaller never deletes HKLM; an administrator must. }
    if (IsWin64 and
        (RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Office\' + Hosts[I] + '\Addins\OMNIX') or
         RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Office\' + Hosts[I] + '\Addins\OMNIX.' + Hosts[I]) or
         RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Office\16.0\' + Hosts[I] + '\Addins\OMNIX') or
         RegKeyExists(HKLM64, 'SOFTWARE\Microsoft\Office\15.0\' + Hosts[I] + '\Addins\OMNIX'))) or
       RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Office\' + Hosts[I] + '\Addins\OMNIX') or
       RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Office\' + Hosts[I] + '\Addins\OMNIX.' + Hosts[I]) or
       RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Office\16.0\' + Hosts[I] + '\Addins\OMNIX') or
       RegKeyExists(HKLM32, 'SOFTWARE\Microsoft\Office\15.0\' + Hosts[I] + '\Addins\OMNIX') then
      Residue := Residue + '- ' + Hosts[I] + ' all-users (HKLM) OMNIX add-in registration remains (an administrator must remove it)' + #13#10;
  end;
  { Read back the maintenance task, dev certificate marker stores
    and ClickOnce cache: folders/registry alone passing used to
    call an uninstall complete with task/cert/deployment residue. }
  if DirExists(ExpandConstant('{localappdata}') + '\Apps\2.0') then
  begin
    { ClickOnce cache is shared: only flag OMNIX-named deployment
      folders, never the whole cache. }
    if FindFirst(ExpandConstant('{localappdata}') +
         '\Apps\2.0\*OMNIX*', FindRec2) then
    begin
      Residue := Residue +
        '- ClickOnce OMNIX deployment cache remains under LocalAppData\Apps\2.0' + #13#10;
      FindClose(FindRec2);
    end;
  end;
  { Maintenance task, read back separately: RemoveMaintenanceTask
    trusts its helper's exit 0 with no read-back, and a surviving
    logon task would re-register OMNIX after a "complete" uninstall.
    schtasks failing to run means presence unknown, never absent. }
  if not MaintenanceTaskKeptForOtherInstall then
  begin
    if not RunBoundedTool(ExpandConstant('{sys}') + '\schtasks.exe',
         '/Query /TN "' + MaintenanceTaskName + '"', 30000,
         TaskResultCode) then
      Residue := Residue + '- maintenance task presence unknown (schtasks could not run): ' + MaintenanceTaskName + #13#10
    else if TaskResultCode = 0 then
      Residue := Residue + '- maintenance task remains: ' + MaintenanceTaskName + #13#10;
  end;
  Residue := Residue + JunctionResidueText;
  ReportPath := ExpandConstant('{userdesktop}') + '\OMNIX-uninstall-residue.txt';
  if (Residue <> '') or (UninstallWarningCount > 0) then
    UninstallResidueFound := True;
  if (Residue = '') and (UninstallWarningCount = 0) then
  begin
    { Clean uninstall also removes a stale residue report from an
      earlier failed one: leaving it forever breaks 'remove
      everything OMNIX created' and misleads the user. A failed
      delete (read-only/locked report) must not read as clean:
      fall through to the residue report below instead of exit. }
    if FileExists(ReportPath) and not DeleteFile(ReportPath) and
       FileExists(ReportPath) then
    begin
      UninstallResidueFound := True;
      Residue := '- stale uninstall residue report could not be ' +
        'deleted: ' + ReportPath + #13#10;
    end
    else
      exit;
  end;
  if SaveStringToFile(ReportPath,
    CustomMessage('ResidueReportHeader') + #13#10 + #13#10 +
    Residue + UninstallWarningText, False) then
    OmnixMsgBox(CustomMessage('UninstallResidueSaved') + ' ' +
      ReportPath, mbError, MB_OK, IDOK)
  else
    OmnixMsgBox(CustomMessage('UninstallResidueUnsaved') + #13#10#13#10 +
      Residue + UninstallWarningText, mbError, MB_OK, IDOK);
end;

{ InitializeUninstall checks Office-running once, but the VSTO step can
  take minutes: Office reopened meanwhile loads OMNIX (registration is
  still present) and its shutdown flush recreates settings/logs after
  the sweep. Recheck at each uninstall step and surface it in the
  residue report instead of silently leaving data behind. }
procedure WarnIfOfficeReopened();
begin
  if OfficeReopenWarned then exit;
  if IsProcessRunning('excel.exe') or IsProcessRunning('winword.exe') or
     IsProcessRunning('powerpnt.exe') then
  begin
    OfficeReopenWarned := True;
    UninstallWarn('UNINSTALL_WARNING: Excel, Word or PowerPoint was opened during uninstall; OMNIX data may have been recreated after the sweep. Close Office and delete any remaining OMNIX folders.');
  end;
end;

{ Silent uninstall used to exit 0 even when residue remained
  (locked settings.dat with API keys): the message box is
  suppressed when silent and the Desktop report is easy to miss,
  so automation/updaters believed OMNIX and its secrets were
  gone. Residue or any uninstall warning now exits 10, the
  same "verification failed" code Setup uses. }
function GetCustomUninstallExitCode(): Integer;
begin
  if UninstallResidueFound or (UninstallWarningCount > 0) then
    Result := 10
  else
    Result := 0;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  TrustHelper, TmpDir, TempDir, ProfileDir: String;
  Residue: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    CaptureAppIdentity();
    CaptureUninstallPayloadManifest();
    WarnIfOfficeReopened();
    RemoveMaintenanceTask();
    { Dual-deployment residue: install ran Microsoft VSTOInstaller, which
      left a ClickOnce cache deployment and a VSTO inclusion-list trust
      entry. Remove that deployment through the same Microsoft tool
      (all three hosts: a deployment can exist for a host that has since
      been uninstalled) BEFORE the files and registry keys go away. A
      failure here is logged and never blocks uninstall; the registry
      cleanup below still removes every OMNIX Addins key. }
    TrustHelper := ExpandConstant('{app}') + '\install-vsto-trust.ps1';
    if FileExists(TrustHelper) then
    begin
      RunSetupPowerShell('-NoProfile -NonInteractive -File "' + TrustHelper +
        '" -InstallDir "' + AppDirForCommandLine('') +
        '" -HostNames "Excel,Word,PowerPoint" -Uninstall -Silent', ResultCode);
      if ResultCode <> 0 then
        UninstallWarn('UNINSTALL_WARNING: Microsoft VSTO deployment removal exit=' + IntToStr(ResultCode) +
          '; ClickOnce/inclusion-list residue may remain, registry cleanup continues.');
    end
    else
      UninstallWarn('UNINSTALL_WARNING: install-vsto-trust.ps1 missing; Microsoft VSTO deployment residue may remain.');
    { Dev-cert cleanup LAST among trust-store writers: VSTOInstaller
      /Uninstall above re-validates signed-manifest trust and can re-add
      the publisher to CurrentUser TrustedPublisher/Root (bec20c4: Root
      was never seeded by the harness yet held the cert after uninstall).
      Files/marker/helper are still present here -- usUninstall runs
      before PerformUninstall deletes them. }
    { Shortcuts pointing into this install folder: Desktop copies
      the user made and the (possibly custom-named) Start Menu
      group. Only .lnk files whose target is under the install
      folder are removed; foreign shortcuts stay. }
    RunSetupPowerShell('-NoProfile -NonInteractive -Command "$shell = New-Object -ComObject WScript.Shell; $app = ''' +
      ExpandConstant('{app}') + '''; foreach ($dir in @(''' +
      ExpandConstant('{userdesktop}') + ''', ''' +
      ExpandConstant('{group}') + ''')) { if (Test-Path -LiteralPath $dir) { Get-ChildItem -LiteralPath $dir -Filter ''*.lnk'' -ErrorAction SilentlyContinue | ForEach-Object { try { $t = $shell.CreateShortcut($_.FullName).TargetPath; if ($t -and $t.StartsWith($app, [StringComparison]::OrdinalIgnoreCase)) { Remove-Item -LiteralPath $_.FullName -Force; Write-Output (''SHORTCUT_REMOVED: '' + $_.FullName) } } catch { } } } }"',
      ResultCode);
    RemoveDevCertificate();
    { Fallback for a missing trust helper/manifest: sweep our VSTO
      inclusion entries directly (no-op when VSTOInstaller already
      removed them). }
    if VstoInclusionEntries(True) > 0 then
      UninstallWarn('UNINSTALL_WARNING: VSTO inclusion-list entry could not be removed.');
    RemoveAddinRegistry();
    PreserveOfficeResiliencyState();
    { Installer-owned setup state (RuntimeRecoveryRequested): a stale flag
      left behind would make a later reinstall skip its one recovery
      restart and report repair/diagnose instead. Remove only this key. }
    DeleteRegKeyVerified('Software\OMNIX');

    InstallLog('=== OMNIX uninstall: VSTO deployment, canonical + legacy + duplicate OMNIX registration removed; Office Resiliency preserved ===');
    WritePreManagedEvidence('uninstalled', False, False, False, -1, -1);
  end;

  if CurUninstallStep = usPostUninstall then
  begin
    // Second-chance sweep of the install folder itself. Declarative delete
    // already removes the app folder, but a file created after install (or
    // left by a helper that was still finishing) must not survive
    // uninstall. The app folder is OMNIX's own per-user install directory;
    // settings/logs live separately under localappdata\OMNIX (below).
    // NOTE: never put Inno constants in brace comments -- the closing
    // brace of a constant ends the Pascal comment early (compile abort).
    { Complete removal (Ali, 2026-12-21): uninstall deletes EVERYTHING
      OMNIX created -- program, logs, settings, cache, chat history,
      learning recipes/memory, user skills, tools and old files under
      LocalAppData and Roaming AppData -- with no prompt and no
      keep-settings option. Only the user's own Office documents remain.
      Locked files (Office still holding a log/journal) are retried. }
    WarnIfOfficeReopened();
    Residue := '';
    { Legacy share-root/drive-root install: report, never sweep
      a root the user may have filled with their own files. }
    if AppDirIsRootLike(ExpandConstant('{app}')) then
      Residue := Residue + ExpandConstant('{app}') +
        ' (unsafe app folder root, not swept)' + #13#10
    else if (not AppIdentityCaptured) and
       PathEntryExists(ExpandConstant('{app}')) then
    begin
      { No OMNIX payload identity was captured before
        declarative deletion: the folder may have been
        repurposed and filled with the user's own files,
        so never recursively delete it. The targeted sweep
        removes only manifest-listed OMNIX files and the
        folder itself only when then empty; anything left
        (user files, locked files) is reported as residue. }
      if not SweepCapturedPayloadFiles() then
        Residue := Residue + ExpandConstant('{app}') +
          ' (no OMNIX payload identity, not swept)' + #13#10;
    end
    else if not RemoveTreeWithRetry(ExpandConstant('{app}')) then
      Residue := Residue + ExpandConstant('{app}') + #13#10;
    if not RemoveTreeWithRetry(ExpandConstant('{userappdata}') + '\OMNIX') then
      Residue := Residue + ExpandConstant('{userappdata}') + '\OMNIX' + #13#10;
    if not (RemoveStartMenuShortcuts(ExpandConstant('{group}')) and
            RemoveStartMenuShortcuts(ExpandConstant('{userprograms}') + '\OMNIX') and
            RemoveStartMenuShortcuts(ExpandConstant('{commonprograms}') + '\OMNIX')) then
      Residue := Residue + 'Start Menu OMNIX shortcut' + #13#10;
    TempDir := ExpandConstant('{%TEMP}');
    if SafeEnvSweepBase(TempDir) then
    begin
      if not RemoveTreeWithRetry(TempDir + '\OMNIX') then
        Residue := Residue + TempDir + '\OMNIX' + #13#10;
      { Downloaded update installers (per-run GUID folders) live under
        TEMP\OMNIX-Update, a sibling the OMNIX sweep above misses. }
      if not RemoveTreeWithRetry(TempDir + '\OMNIX-Update') then
        Residue := Residue + TempDir + '\OMNIX-Update' + #13#10;
    end
    else if TempDir <> '' then
    begin
      if PathEntryExists(TempDir + '\OMNIX') then
        Residue := Residue + TempDir + '\OMNIX (unsafe TEMP base, not swept)' + #13#10;
      if PathEntryExists(TempDir + '\OMNIX-Update') then
        Residue := Residue + TempDir + '\OMNIX-Update (unsafe TEMP base, not swept)' + #13#10;
    end;
    { Runtime temp files use Path.GetTempPath() (TMP, then TEMP, then
      USERPROFILE): when TMP differs from TEMP the capture folder lives
      under TMP, so sweep it too. Guarded: an unset TMP must never
      become a root-relative delete. }
    TmpDir := ExpandConstant('{%TMP}');
    if (CompareText(TmpDir, TempDir) <> 0) then
    begin
      if SafeEnvSweepBase(TmpDir) then
      begin
        if not RemoveTreeWithRetry(TmpDir + '\OMNIX') then
          Residue := Residue + TmpDir + '\OMNIX' + #13#10;
        if not RemoveTreeWithRetry(TmpDir + '\OMNIX-Update') then
          Residue := Residue + TmpDir + '\OMNIX-Update' + #13#10;
      end
      else if TmpDir <> '' then
      begin
        if PathEntryExists(TmpDir + '\OMNIX') then
          Residue := Residue + TmpDir + '\OMNIX (unsafe TMP base, not swept)' + #13#10;
        if PathEntryExists(TmpDir + '\OMNIX-Update') then
          Residue := Residue + TmpDir + '\OMNIX-Update (unsafe TMP base, not swept)' + #13#10;
      end;
    end;
    ProfileDir := UserProfilePath();
    if (ProfileDir <> '') and
       not RemoveTreeWithRetry(ProfileDir + '\OMNIX') then
      Residue := Residue + ProfileDir + '\OMNIX' + #13#10;
    { Path.GetTempPath() falls back to USERPROFILE when TMP and TEMP
      are both unset: runtime captures then live in USERPROFILE OMNIX,
      which no other sweep covered. }
    if (TempDir = '') and (TmpDir = '') then
    begin
      ProfileDir := ExpandConstant('{%USERPROFILE}');
      if SafeEnvSweepBase(ProfileDir) then
      begin
        if not RemoveTreeWithRetry(ProfileDir + '\OMNIX') then
          Residue := Residue + ProfileDir + '\OMNIX' + #13#10;
      end
      else if (ProfileDir <> '') and
         PathEntryExists(ProfileDir + '\OMNIX') then
        Residue := Residue + ProfileDir + '\OMNIX (unsafe USERPROFILE base, not swept)' + #13#10;
    end;
    { Fallback data trees (see VerifyUninstallComplete): sweep
      USERPROFILE AppData Local/Roaming OMNIX when they differ
      from the Inno constants, guarded like TEMP. }
    ProfileDir := ExpandConstant('{%USERPROFILE}');
    if SafeEnvSweepBase(ProfileDir) then
    begin
      if CompareText(ProfileDir + '\AppData\Roaming\OMNIX',
           ExpandConstant('{userappdata}') + '\OMNIX') <> 0 then
        if not RemoveTreeWithRetry(ProfileDir +
             '\AppData\Roaming\OMNIX') then
          Residue := Residue + ProfileDir +
            '\AppData\Roaming\OMNIX' + #13#10;
      if CompareText(ProfileDir + '\AppData\Local\OMNIX',
           ExpandConstant('{localappdata}') + '\OMNIX') <> 0 then
        if not RemoveTreeWithRetry(ProfileDir +
             '\AppData\Local\OMNIX') then
          Residue := Residue + ProfileDir +
            '\AppData\Local\OMNIX' + #13#10;
    end
    else if (ProfileDir <> '') and
       (PathEntryExists(ProfileDir + '\AppData\Local\OMNIX') or
        PathEntryExists(ProfileDir + '\AppData\Roaming\OMNIX')) then
      Residue := Residue + ProfileDir +
        '\AppData OMNIX (unsafe USERPROFILE base, not swept)' + #13#10;
    { LocalAppData last: InstallLog writes there, so nothing may log
      after this sweep or it recreates the folder. Suppress logging
      first: VerifyUninstallComplete below probes the maintenance
      task via RunBoundedTool, whose helper output (and launch-error
      path) logs through InstallLog and would recreate
      LocalAppData OMNIX logs as residue after a clean sweep. }
    InstallLogSuppressed := True;
    if not RemoveTreeWithRetry(ExpandConstant('{localappdata}') + '\OMNIX') then
      Residue := Residue + ExpandConstant('{localappdata}') + '\OMNIX' + #13#10;
    if Residue <> '' then
    begin
      UninstallResidueFound := True;
      { Locked residue (settings.dat with API keys, history, logs) must
        never be a silent success: tell the user exactly what remains
        so it can be deleted after closing whatever holds it. Silent
        uninstall suppresses the box, as with every other prompt. }
      OmnixMsgBox(CustomMessage('UninstallLockedFolders') + #13#10#13#10 +
        Residue, mbError, MB_OK, IDOK);
    end;
    VerifyUninstallComplete();
  end;
end;
