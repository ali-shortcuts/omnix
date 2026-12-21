# OMNIX live-test plan — can we install Windows + Office here and test for real?

Date checked: **2026-12-19**. Sources are listed at the end; prices and
eligibility rules change, so re-check before spending money.

## Short answer

**No — not in this Linux VM, not legally and not usefully.** There is no
`/dev/kvm` (no nested virtualization), ~7.8 GiB RAM mostly used, 4 vCPU.
Every route that puts real desktop Office + the OMNIX VSTO add-in in front of
us needs either hardware virtualization we do not have, a Windows/Office
license + interactive sign-in we do not have here, or a real Windows machine.

What we *can* do, and have implemented, is a ladder that proves as much as
possible at each rung and is explicit about what remains unproven:

1. **Here / Linux CI** — database-engine logic tests (existing).
2. **GitHub-hosted real Windows** — new `windows-smoke.yml`: build, compile
   Lite + Offline installers, Office-less refusal, and a full silent
   install → registry/task/diagnostics → uninstall lifecycle against
   **simulated** Office host stubs.
3. **File-compatibility check** — generated `.xlsx/.docx/.pptx` opened by
   LibreOffice and/or Office on the web (proves files, not the add-in).
4. **Real Windows + licensed Office** — user's PC, a Hyper-V VM on it, a
   Windows 365 Cloud PC, or Azure Virtual Desktop; existing
   `real-office-interactive.yml` self-hosted workflow runs there.
5. **Final acceptance on the user's PC** with the exact installer
   (`docs/PRODUCTION-EVIDENCE-RUNBOOK.md`).

Only rungs 4–5 can prove OMNIX really loads in Excel/Word/PowerPoint, shows
the Ribbon/task pane, and builds a database correctly in Office. No emulator
trick changes that, because OMNIX is a **VSTO** add-in: Microsoft documents
COM/VSTO add-ins as running only in Office on Windows, unlike Office.js web
add-ins which also run in Office on the web [16][17].

Hard rules applied throughout: no pirated Windows/Office, no unlicensed
copies, no activation bypasses, no Trust Center weakening to obtain a PASS.

## Environment constraints (this VM)

| Fact | Consequence |
| --- | --- |
| Linux VM, **no `/dev/kvm`** | No KVM/hardware acceleration; any Windows guest is pure CPU emulation (QEMU TCG). VirtualBox/VMware would face the same missing nested virtualization. |
| ~7.8 GiB RAM, mostly used; 4 vCPU | A Windows 11 guest alone wants ≥4 GB RAM [12]; Microsoft 365 Apps want 4 GB RAM and 4 GB disk [11]. Host + guest + Office does not fit without starving everything. |
| 149 GB free disk | Disk is not the blocker. |
| No Wine/QEMU/VirtualBox installed | Installing them is possible; it does not fix the rows above. |

## Evidence table

| Route | Verdict | Key evidence |
| --- | --- | --- |
| Wine / CrossOver + modern Office + VSTO | **No** | WineHQ AppDB rates Office 365 Business **Garbage** (Wine 11.0, Feb 2026 test: install fails mid-way) [1]; 32-bit Office 2016 is only Silver, 2021/365 Garbage [2]. CodeWeavers is **ending** CrossOver support for Office 2016/365 from CrossOver 26; Office updates keep breaking it, 2FA sign-in is unsolved, and installing into a Windows 10 bottle raises licence-activation problems they call legally suspect [3]. No evidence was found that the VSTO runtime + COM add-in loading + WPF task pane works under Wine; Wine Mono does not provide WPF, so native .NET Framework 4.8 via winetricks would also be required [4]. |
| QEMU TCG Windows 10/11 in this VM | **No** | Without KVM, QEMU's TCG translates every guest instruction in software; sources put it roughly **10× to 10–100× slower** than native/KVM [5][6][7]. Windows 11 also needs UEFI/Secure Boot, TPM 2.0 and a supported CPU [12] — emulated CPU/TPM adds setup friction and unsupported-configuration risk. Windows 10 support ended 2025-10-14 [12]. Legal media exists (90-day Enterprise evaluation ISO [8]), but Office still needs its own licence/activation. |
| GitHub Actions `windows-2022` (real Windows, no Office) | **Yes — implemented** | Hosted Windows runners are real Windows VMs, run as administrator with UAC disabled, 4 vCPU / 16 GB / ~14 GB free SSD (public-repo standard) [9]. The image includes Visual Studio + Inno Setup but **not** desktop Office [10]. Perfect for build + installer lifecycle; cannot prove Office loading. |
| Install Microsoft 365 Apps on a GitHub runner via ODT | **No (licensing/practicality)** | Technically ODT can silently install from the CDN with admin rights, and Windows Server 2022 is a supported OS [11][14]. But activation needs a licensed user: shared computer activation requires an eligible plan (Microsoft 365 Apps for enterprise plans, or Business Premium) and each user signing in with their own account [13]. A runner account is not that licensed user; putting tenant credentials/MFA into CI secrets is a security and fragility problem, unactivated Office runs reduced-functionality, and Office automation expects an interactive desktop. Download size/time and the ~14 GB free disk add risk for no trustworthy result. |
| M365 developer tenant + Office on the web | **Only for files / future Office.js** | The free E5 developer sandbox is **not open signup**: eligibility is Visual Studio Professional/Enterprise subscribers, ISV/partner programs, or Premier/Unified Support customers [15]. Office on the web runs Office.js add-ins, not VSTO [16][17], so it proves nothing about OMNIX loading. It can still open a generated workbook to check formulas/layout. If eligible, the E5 tenant *does* include desktop apps licensing usable on a real Windows machine (rung 4). |
| Azure VM / AVD / Windows 365 Cloud PC | **Yes, if account + payment work** | Real Windows + licensed Office is the correct cloud route. Windows 365 Business needs no other Microsoft licences to buy/deploy; Enterprise/Flex need Windows Enterprise + Intune + Entra ID P1 per user [19][20]. Plain Azure Windows-client VMs are licence-restricted (virtual-desktop rights come from specific per-user licences) [18]; a Windows Server VM includes the Server licence in the hourly rate but Microsoft 365 Apps licensing on a shared/RDS-style host still needs shared-computer-activation-eligible licensing [13]. Azure free account: $200 credit / 30 days for new customers, phone + non-prepaid card required [21]. |
| LibreOffice file check | **Yes, narrow** | LibreOffice opens/saves `.docx/.xlsx/.pptx` [22]. Headless conversion can prove generated files are valid OOXML and recalculate/render. It proves nothing about VSTO, COM, Ribbon, task pane, or Excel-exact formula behaviour. |
| User's PC (or Hyper-V VM on it) | **Yes — final rung** | Real Windows, real licensed Office, interactive desktop, normal Defender/SmartScreen. Existing `real-office-interactive.yml` + bound acceptance tools are built for exactly this. |

## Route details

### 1. Wine / CrossOver

Even the best case is the wrong test: a limping 32-bit Office 2016 under Wine
(Silver at best [2]) is not the Click-to-Run Microsoft 365 / Office 2021+
environment OMNIX users run, and any failure could be Wine rather than OMNIX.
On top of Office itself, OMNIX needs, in one prefix: .NET Framework 4.8
(Wine Mono lacks WPF [4]; winetricks `dotnet48` is a workaround, not a
supported platform), the Microsoft VSTO runtime (`vstor_redist.exe`, a
Windows-only redistributable [23]), VSTOInstaller deployment/trust, COM
add-in discovery, and a WPF task pane hosted through WinForms `ElementHost`
in Office. No AppDB/CodeWeavers evidence was found for that stack working.
CrossOver is also paid, still needs a genuine Office licence, and its vendor
is dropping Office support [3]. **Decision: do not spend time here.**

### 2. Windows VM inside this Linux VM (QEMU TCG, no KVM)

Legal media is not the main problem: Microsoft offers a free 90-day
Windows 11 Enterprise evaluation ISO through the Evaluation Center (register,
download, no product key; hourly shutdowns after expiry) [8]. Office has no
equivalent general free evaluation found; it needs a subscription/trial with
account (and usually payment method), a volume licence, or an eligible
developer tenant [13][15].

Speed and memory are the problem. With TCG at roughly 10–100× slower than
native [5][6], arithmetic alone kills it (estimates, labelled as such):

- Native Windows install + OOBE ≈ 20–40 min → **≈3–30+ hours** emulated,
  before Office Click-to-Run download/install and Windows Update.
- Native boot ≈ 30 s → **≈5–50 min** per boot; every test iteration pays it.
- Interactive Excel + WPF pane at 1/10–1/100 CPU speed is not a usable
  live test; timeouts in OMNIX/provider calls would be artefacts.
- RAM: guest ≥4 GB (Windows 11 minimum [12]) + Office 4 GB minimum [11]
  against a 7.8 GiB host that is already mostly used → swapping on both
  sides, making the above worse.

Add TPM 2.0 / Secure Boot / supported-CPU checks [12] against emulated
hardware (OVMF + swtpm can be assembled, but CPU-model support and
unsupported-configuration risk remain; bypasses are out of scope), plus
Windows 10 being out of support since 2025-10-14 [12]. **Decision: no.**
If `/dev/kvm` ever becomes available, revisit: QEMU/KVM + evaluation ISO +
licensed Office would become a legitimate rung-4 machine.

### 3. GitHub Actions real Windows

This is the strongest feasible automation today, and it is implemented as
`.github/workflows/windows-smoke.yml` (details below). Runner facts that
shape it: administrator with UAC disabled, ephemeral VM, no Office in the
image, ~14 GB free SSD [9][10]. `windows-2022` is pinned to match
`build.yml`, because its Visual Studio includes the VSTO Office tools; the
newer `windows-latest` image reportedly dropped that component
(actions/runner-images issue #13986 [10]), and `build/ensure-vsto-sdk.ps1`
remains the fallback.

Installing real Microsoft 365 Apps on the runner with the Office Deployment
Tool was considered and rejected for licensing/practicality, not because the
bits cannot download: ODT silent install needs admin (available) and
Server 2022 is supported [11][14], but activation requires an eligible
licence and a real user sign-in (shared computer activation plans and rules
in [13]). There is no legitimate "CI service account" Office licence to
borrow, tenant credentials do not belong in workflow secrets, MFA/first-run
prompts are interactive, and an unactivated/reduced-functionality Office
would not prove normal add-in behaviour anyway. **Decision: no Office on
hosted runners; Office belongs on rung 4 machines.**

### 4. Other legitimate routes

- **M365 developer tenant:** only if eligible [15]. Value is licensing for
  desktop apps on a real Windows machine + Office on the web for file
  checks. It does not create a Windows machine and cannot run VSTO in the
  browser [16][17].
- **Windows 365 Cloud PC:** cleanest cloud option. Business edition, US list
  prices read Oct 2026: 2 vCPU/4 GB/64 GB $25.60/user/month, 2 vCPU/8 GB/
  128 GB $36.00, 4 vCPU/16 GB/128 GB $56.00 [19][20]. Office apps are **not**
  included; add a Microsoft 365 plan with desktop apps (e.g. Business
  Standard/Premium; secondary sources put them at $14/$22 per user/month
  from Jul 2026 [20]). Realistic all-in for a usable 2 vCPU/8 GB test PC:
  **≈$50–58/month**, monthly terms vary — check commitment/cancellation
  before buying. Needs a Microsoft 365 tenant, admin setup, and a payment
  method; whether signup/billing works from Afghanistan was **not verified**
  and must be checked first — payment is the likely blocker, not technology.
- **Azure:** free account gives new customers $200 credit for 30 days, but
  signup needs a phone number and a non-prepaid credit/debit card [21].
  Afghanistan appears in Azure's availability list in the checked source
  [21], but card acceptance from Afghanistan is unverified. A Windows Server
  VM can host a test desktop (Server licence in the hourly rate; deallocate
  when idle or it keeps billing), but Microsoft 365 Apps licensing on that
  host still needs care [13], and Windows-client VMs in Azure need specific
  per-user virtual-desktop licences [18]. Azure Virtual Desktop is the
  licence-clean Azure route and pairs with Microsoft 365 E3/E5 or Business
  Premium; it is more setup than Windows 365 for one tester.
- **Hyper-V VM on the user's PC:** free with Windows Pro/Enterprise,
  checkpoints give clean-install/repair/restart scenarios, licensed Office
  inside. See `docs/ISOLATED-OFFICE-LAB.md`. This plus the existing
  self-hosted interactive workflow is the best value rung 4.
- **LibreOffice:** add a future Ubuntu job only when committed sample files
  exist (or a headless exporter exists): `soffice --headless --convert-to
  pdf` each sample `.xlsx/.docx/.pptx`, assert exit 0 and non-empty output.
  Proves OOXML validity/recalculation in LibreOffice [22]; does not prove
  Excel behaviour. Not implemented now because the database tests are pure
  logic and produce no Office files to check.

## Decision ladder

| Rung | Where | Proves | Does NOT prove | Cost / account |
| --- | --- | --- | --- | --- |
| 0 | Linux here + `database-tests.yml` | Database compiler/templates/formula logic, localization parity | Anything Windows/Office | Free |
| 1 | `windows-smoke.yml` on `windows-2022` | Real-Windows build; Lite+Offline compile; Office-less refusal; silent install files/registry/task/diagnostics/uninstall lifecycle vs simulated hosts | Real Office load, Ribbon/pane, COM, database build in Office, trust prompt UX, SmartScreen | Free on public repo; Windows minutes on private |
| 2 | LibreOffice headless / Office on the web (manual or future job) | Generated files open, formulas calculate, layout roughly right | Add-in loading or Excel-exact behaviour | Free; web needs Microsoft account |
| 3 | Cloud PC / AVD / Hyper-V VM + licensed Office + `real-office-interactive.yml` | Real Office load, Ribbon/pane, COM acceptance, restart/repair/uninstall in a clean Windows | User's exact PC/Office build, consumer security prompts as-is | Cloud ≈$50–58/mo all-in estimate, or free Hyper-V + existing Office licence |
| 4 | User's PC, exact installer, production runbook | Final acceptance: exact binary, exact Office, normal security settings | Other Office versions/architectures not tested | Existing PC + Office licence |

## Implemented: `.github/workflows/windows-smoke.yml`

Triggers: manual dispatch, plus push/PR to `main` when `installer/**`,
`build/**`, `src/**/*.csproj`, or the workflow itself changes. It does not
edit existing workflows. **It has not run yet** — it runs only when pushed /
dispatched, so no pass is claimed here. First run may legitimately go red;
logs are uploaded as the `omnix-windows-smoke-<run_id>` artifact either way.

Steps, in order:

1. Checkout exact commit; report OS/admin/UAC, Office-host absence,
   VSTO-runtime registrations, .NET Framework release, free disk. Fails if
   real Office appears on the image (then this design must be revisited).
2. Build exactly like `build.yml`: Defender workspace exclusion during
   compile only, `microsoft/setup-msbuild`, `ensure-vsto-sdk.ps1`,
   non-exportable development signing certificate, NuGet restore,
   `build-with-fallbacks.ps1`, `package.ps1`, payload/hollow-installer and
   build-identity source-commit guards.
3. Download official `vstor_redist.exe`, verify Microsoft Authenticode
   signature + SHA-256; install Inno Setup; compile **Lite** (hash-pinned
   download variant) and **Offline** (bundled variant); assert compile logs
   contain all host payloads and Lite does not contain the redistributable.
4. Remove Defender exclusion. **Phase A:** silent Lite install on the
   Office-less runner must refuse with "No supported desktop Excel, Word or
   PowerPoint installation was detected", preserve an existing-install
   marker, and create no payload, add-in registry keys, uninstall entry, or
   scheduled task.
5. **Phase B prep (test harness only):** import the development publisher
   certificate into CurrentUser TrustedPublisher + Root — the documented
   prerequisite for silent VSTO deployment, since `VSTOInstaller /Silent`
   does not install when a trust prompt would be required [24]. The OMNIX
   installer itself must never do this (contract gates forbid it); cleanup
   removes the certificate. This does not prove the interactive prompt flow.
6. Plant simulated host stubs (`EXCEL.EXE`/`WINWORD.EXE`/`POWERPNT.EXE`
   copies of `whoami.exe` plus a marker file) under
   `Program Files\Microsoft Office\root\Office16`, where installer and
   maintenance detection look. Refuses to plant if that directory already
   has files. Stubs are never executed; a workflow warning labels them.
7. **Phase B install:** silent Lite install to a temp directory, 10-minute
   bound. Expected contract: `install-debug.log` shows all three hosts
   detected, canonical registration `pass=yes` ×3, registration
   maintenance exit 0, `post-install-verify exit=21` (COM verification
   cannot pass without real Office), and exactly one coherent setup
   outcome keyed on the Microsoft deployment step: exit **10** /
   `verified=no trustPending=no deploymentOk=yes` when deployment
   completed, or exit **11** / `verified=yes trustPending=yes
   deploymentOk=no` when silent VSTOInstaller refused the self-signed
   development publisher (pending first-load trust prompt, not a failed
   install). Any other combination fails for deliberate review.
8. Assert installed files vs payload inventory, assembly hashes vs
   `OMNIX-build-identity.json` and tested commit, no `.pfx`, no
   `vstor_redist.exe` left by Lite, canonical
   `HKCU\Software\Microsoft\Office\<Host>\Addins\OMNIX` values
   (`Manifest=file:///...|vstolocal`, `LoadBehavior=3`, `FriendlyName`),
   no legacy `16.0`/`15.0` keys, uninstall entry, Limited maintenance task.
   VSTO inclusion-list entries are reported, not asserted.
9. Bundled diagnostics via child Windows PowerShell 5.1 processes:
   installed `office-registration-maintenance.ps1 -AuditOnly` must pass
   with 3 hosts/correct registration; installed `post-install-verify.ps1`
   must report payload-identity PASS and exit 21. `tools/OMNIX-Diagnose.bat`
   is deliberately not run (interactive `pause`, checks legacy keys).
10. Silent uninstall, 180-second bound, then clean-removal assertions
    (payload, canonical/legacy registry, uninstall entry, task gone;
    simulated Office untouched). Settings/logs and certificate-store state
    are reported, not asserted (see known gaps).
11. Always: collect logs, write job summary with proves/does-not-prove,
    remove stubs/certificates/Defender exclusion, upload artifact.

### Known gaps this workflow surfaces (installer-owned, not fixed here)

- **Silent uninstall hang (expected red until fixed):**
  `installer.iss` `CurUninstallStepChanged(usPostUninstall)` asks about
  deleting settings with plain `MsgBox()`. Inno Setup cannot suppress
  `[Code]` `MsgBox` with `/SUPPRESSMSGBOXES` [25], so silent uninstall
  waits forever on an invisible dialog. The workflow bounds it at 180 s,
  kills it, and fails with that diagnosis while still running
  clean-removal assertions. Fix: `SuppressibleMsgBox(..., MB_YESNO, IDNO)`
  or skip the prompt when `UninstallSilent`.
- **Development-certificate store cleanup (fixed in code, unproven on
  Windows):** `package.ps1` now invokes `classify-dev-cert.ps1` and stages
  `dev-cert-thumbprint.txt` only for a self-signed development certificate;
  uninstall validates the hex thumbprint and removes that exact
  certificate from the current-user TrustedPublisher/Root stores. The
  smoke workflow asserts the marker is installed and the CurrentUser
  TrustedPublisher entry is gone after uninstall.
- **VSTO deployment leftovers (fixed in code, unproven on Windows):**
  uninstall now calls `install-vsto-trust.ps1 -Uninstall`, which runs
  Microsoft `VSTOInstaller /Uninstall` for all three hosts (ClickOnce
  cache / inclusion-list removal) before registry cleanup; install and
  maintenance also remove the duplicate `OMNIX.<Host>` Addins key the
  deployment creates beside the canonical `OMNIX` key, and the smoke
  workflow fails if any duplicate remains.
- **Trust-pending reporting (fixed in code):** when Microsoft deployment
  does not complete and the add-in therefore does not connect during
  post-install verification, Setup reports trust-pending (exit 11, "open
  Office and choose Install") instead of verification FAILED (exit 10).
- **Prerequisite acquisition may be unexercised:** if the runner image
  already has the VSTO runtime (likely with Visual Studio Office tools),
  Phase B does not test Lite's download/hash/signature path or Offline's
  bundled path. The environment step reports runtime registrations so this
  is visible in every run. A clean-machine prerequisite test belongs on
  rung 3/4 snapshots (see `docs/ISOLATED-OFFICE-LAB.md` scenarios).

## Exact remaining steps on the user's PC (short)

1. Download the exact candidate **Lite** installer (Offline if the PC has no
   internet) plus its SHA-256 from the same build; verify the hash.
2. Close Excel/Word/PowerPoint. Run the installer; accept the Microsoft
   VSTO trust prompt if shown; note any SmartScreen/Defender prompt exactly
   as shown (screenshot).
3. Open Excel: OMNIX tab visible, **Open Workspace** opens the docked pane.
   Repeat quickly in Word and PowerPoint.
4. In Excel, ask OMNIX to build one ready sample database; check tables,
   formulas, totals, and that verification passes. Save, close, reopen.
5. Restart Windows once; reopen Excel; confirm OMNIX still loads.
6. Send back: installer hash, Windows/Office versions, screenshots, and
   `%LOCALAPPDATA%\OMNIX\logs\install-debug.log`,
   `post-install-verify.log`, `startup-debug.log`.
7. For formal evidence, run `docs/PRODUCTION-EVIDENCE-RUNBOOK.md` /
   `real-office-interactive.yml` instead of ad-hoc checks; do not treat
   screenshots alone as production PASS.

## What remains unproven, and why

Real Office loading, Ribbon/task-pane rendering, COM read/write/undo,
database building inside Excel, provider round trips, restart persistence,
repair/upgrade, consumer Defender/SmartScreen, and the interactive VSTO
trust prompt all require real desktop Office on real Windows with a licence
and an interactive user. This VM has no hardware virtualization and not
enough RAM; Wine/CrossOver cannot run modern Office + VSTO credibly;
hosted runners have no Office and no legitimate way to activate it in CI.
That is a licensing/hardware boundary, not a lack of trying — rungs 3–4 are
the honest way across it.

## Sources (checked 2026-12-19)

1. WineHQ AppDB, Microsoft Office 365 Business (Garbage, Wine 11.0): https://appdb.winehq.org/objectManager.php?sClass=version&iId=36167
2. AppDB ratings summary (2016 32-bit Silver; 2021/365 Garbage): https://vmheaven.io/blog/guides/run-windows-programs-on-linux
3. CodeWeavers forum, ending Office 2016/365 support: https://www.codeweavers.com/compatibility/crossover/forum/microsoft-office-365??%3Fmsg=237225;msg=343162
4. Wine Mono (no WPF; remove before .NET Framework install): https://gitlab.winehq.org/mono/wine-mono/-/tree/ba0512354c14a7fbc99e9dadf63da880ab416e01
5. QEMU system emulation / TCG introduction: https://qemu-67aa4a.gitlab.io/system/introduction.html
6. TCG vs KVM performance (orders of magnitude / ~10×): https://www.diskinternals.com/guides/kvm-vs-qemu/
7. TCG 10–100× slower than KVM: https://ttlab.hopto.org/lesson/virtualization-qemu/r-vm-kvm?lang=en
8. Windows 11 Enterprise 90-day evaluation ISO: https://www.itechtics.com/windows-11-enterprise-iso/
9. GitHub-hosted runners reference (specs, admin/UAC): https://docs.github.com/en/actions/reference/runners/github-hosted-runners
10. Runner image software (Windows 2022; no Office) and VSTO component issue: https://github.com/actions/runner-images/blob/main/images/windows/Windows2022-Readme.md and https://github.com/actions/runner-images/issues/13986
11. Microsoft 365 Apps system requirements (Server 2022, 4 GB RAM/disk): https://support.microsoft.com/office/system-requirements/system-requirements-for-microsoft-365-for-business-education-and-government-use
12. Windows 10 end of support 2025-10-14; Windows 11 requirements: https://www.hp.com/sg-en/tech-takes/software/buyers-guide/windows-10-support-ending-windows-11-upgrade-guide.html
13. Shared computer activation overview (eligible plans, per-user sign-in): https://learn.microsoft.com/pl-pl/microsoft-365-apps/licensing-activation/overview-shared-computer-activation
14. Deploy Microsoft 365 Apps with ODT from the cloud: https://learn.microsoft.com/bs-latn-ba/microsoft-365-apps/deploy/deploy-microsoft-365-apps-cloud
15. Microsoft 365 Developer Program FAQ (eligibility): https://learn.microsoft.com/en-us/office/developer-program/microsoft-365-developer-program-faq
16. Office Add-ins platform overview (Office.js vs COM/VSTO): https://learn.microsoft.com/sl-si/office/dev/add-ins/overview/office-add-ins
17. Office Add-ins glossary (VSTO Windows-only): https://learn.microsoft.com/en-us/office/dev/add-ins/resources/resources-glossary
18. Windows 11 licensing for virtual desktops: https://www.microsoft.com/licensing/guidance/Windows-11-Licensing-for-Virtual-Desktops
19. Windows 365 pricing/plans (Oct 2026 secondary summary): http://www.NetSysGroup.com/blog/windows-365-pricing
20. Windows 365 Business cost/requirements (Sep 2026 secondary summary): https://coastalgrowthco.com/blog/windows-365-cloud-pc-small-business/
21. Azure free account / pay-as-you-go ($200/30 days, card + phone, availability): https://azure.microsoft.com/en-us/pricing/purchase-options/azure-account?icid=azure-container-instances
22. LibreOffice with Microsoft Office formats: https://help.libreoffice.org/26.8/en-ZA/text/shared/guide/ms_user.html
23. Visual Studio 2010 Tools for Office Runtime download: https://www.microsoft.com/en-us/download/details.aspx?id=105522
24. VSTO ClickOnce deployment / VSTOInstaller `/Silent` trust behaviour: https://learn.microsoft.com/en-us/visualstudio/vsto/deploying-an-office-solution-by-using-clickonce
25. Inno Setup silent switches; `[Code]` `MsgBox` not suppressible: https://licenseseat.com/silent-install-switches
