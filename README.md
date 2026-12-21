# omnix

Native AI workspace for Microsoft Office.

OMNIX is a Windows Office AI bridge: a native **C# / WPF / VSTO** add-in that connects **Excel, Word and PowerPoint** to local AI runtimes, cloud providers and custom OpenAI/Anthropic/Gemini-compatible endpoints from one docked workspace inside Office.

> **Release status: v0.1.** Built and hardened in Windows CI (8,732 tests passing), but real desktop Excel/Word/PowerPoint validation is still pending — green hosted CI is not a substitute for a real Office machine. Version numbers are always exactly two numbers (v0.1, then v0.2 …); upgrades collect under v0.1 until proven on real Office.

## Download and install

Download from the [v0.1 release](https://github.com/ali-shortcuts/omnix/releases/tag/v0.1):

- **`OMNIX-Setup-0.1-Lite.exe`** (~3.0 MB) — recommended when you have internet; downloads the Microsoft VSTO runtime only if missing (SHA-256 + Authenticode checked, with consent).
- **`OMNIX-Setup-0.1-Offline.exe`** (~44.6 MB) — everything bundled, for offline/USB installs.
- `SHA256SUMS.txt` — checksums for both installers.

1. Close Excel, Word and PowerPoint.
2. Run the installer and review the normal Microsoft deployment prompts.
3. If the installer requests a Windows restart, restart and run Setup again.
4. Open a document, workbook or presentation and look for the **OMNIX** tab.

**Bug monitor:** every install/load/runtime error is recorded automatically in `%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json` (created by the installer even if the add-in never loads; API keys and document content are never stored). In OMNIX: About → **Bug monitor / مانیتور باگ** → **Save complete bug report (JSON)**, then attach that file to a [bug report](https://github.com/ali-shortcuts/omnix/issues/new/choose). See [docs/DIAGNOSTICS.md](docs/DIAGNOSTICS.md).

**Database engine:** asking for a database (school, clinic, attendance/payroll, shop, or a custom system) now goes through a deterministic compiler: the model fills a compact spec or picks an Afghan template, and code generates sheets, formulas, drop-downs, Jalali dates, AFN formats and a summary in visible, verified stages. See [docs/DATABASE-ENGINE.md](docs/DATABASE-ENGINE.md) and the [real-machine checklist](docs/DATABASE-REAL-MACHINE-TEST.md). Pure-logic tests run in CI on Linux; real Excel behaviour still requires the machine gates above.

**Status:** CI builds and automated checks pass (8,732 tests). Actual Office UI behaviour on a real machine remains to be proven; report what you see with the bug-monitor file above.

## Repository guide

| Location | Purpose |
| --- | --- |
| `src/` | Shared core and Excel, Word, PowerPoint add-ins |
| `installer/` | Windows setup and prerequisite handling |
| `build/` | Packaging, checks and release evidence |
| `tools/` | Diagnostics and real-machine acceptance |
| `docs/` | Architecture and operating guides |
| `.github/workflows/` | Automated builds and releases |

Full documentation index: [docs/README.md](docs/README.md).

Develop on **`main`**. See [engineering playbook](docs/ENGINEERING-PLAYBOOK.md), [isolated Office testing](docs/ISOLATED-OFFICE-LAB.md), and [production acceptance](docs/PRODUCTION-EVIDENCE-RUNBOOK.md).

## Installer behavior

The installer checks Office, .NET Framework 4.8 and VSTO prerequisites before replacing existing files. Close all Office applications before installing. A prerequisite restart stops the upgrade so the existing installation is preserved. Post-install verification failure returns exit code `10`, including in silent mode.

In Settings, a manually entered model is kept even if a server has no model catalog. **Test Connection** sends a small text request to that selected model, subject to the configured privacy mode; provider usage charges may apply. A successful text test does not claim Vision support.

## Product contract

```text
Microsoft Office
  Excel / Word / PowerPoint
        │
        ▼
Native OMNIX Ribbon + docked WPF Workspace
        │
        ▼
Office Context Engine
  structured selection/document/slide context
  + bounded visual capture when needed
        │
        ▼
Privacy Gate + Context Limiter + Whitelisted Tool Executor
        │
        ▼
OMNIX AI Gateway
        │
        ├── Local AI: Ollama / LM Studio
        ├── Cloud (free-first): Kilo / Z.ai GLM / Groq / OpenRouter / Cloudflare / Cohere / Qwen / SambaNova / Gemini / NVIDIA …
        └── Custom OpenAI-, Anthropic- or Gemini-compatible endpoint
```

OMNIX is the bridge, not the destination. The user works in Office; OMNIX obtains the minimum relevant Office context, routes it according to the privacy policy, streams the model response back into the side panel and exposes only narrowly scoped Office actions.

## What v0.1 contains

- **Three native Office hosts** — `OMNIX.Excel`, `OMNIX.Word`, `OMNIX.PowerPoint` share one `OMNIX.Core`.
- **No browser/Web UI/Node.js dependency** for normal operation. The main UI is WPF hosted in a VSTO Custom Task Pane.
- **Compact docked workspace** — designed around a narrow Office side panel rather than a web page squeezed into Office.
- **Per-window isolation** — each Office document window owns its own workspace controller, AI gateway, provider state, cancellation token, cloud-consent session and conversation context.
- **Streaming + cancellation** — provider responses stream into the rendered chat; Stop cancels the active request.
- **Structured Office context** — bounded Excel ranges/values/formulas, Word selection/document structure, and PowerPoint slide/presentation text are read through host adapters.
- **Vision** — current Office view/selection capture, Excel chart capture and PowerPoint slide capture can be attached to Vision-capable models. The model is explicitly told not to claim visibility outside the captured/structured scope.
- **Local AI** — Ollama and LM Studio are discovered in the background and can be preferred when available.
- **Cloud/custom providers, free-first** — Kilo (keyless), Z.ai GLM, Groq, OpenRouter, Cloudflare Workers AI, Cohere, Qwen, SambaNova, Gemini, NVIDIA and more, plus custom OpenAI-, Anthropic- or Gemini-compatible endpoints. See [docs/PROVIDER_MATRIX.md](docs/PROVIDER_MATRIX.md).
- **Dynamic provider behavior** — live model discovery is used where supported. OpenRouter runtime acceptance prefers `openrouter/free` and current `:free` routes before paid routes. Free/free-tier/trial status is treated as provider/account dependent rather than guaranteed forever.
- **Privacy modes** — `Local Only`, `Cloud Allowed`, `Ask Before Sending`. Enforcement occurs in the AI Gateway before a cloud provider's send path, not just in the UI.
- **DPAPI-protected API keys** — provider keys are protected for the current Windows user in `%LOCALAPPDATA%\OMNIX\settings.dat`; plaintext keys are not written to logs or reports.
- **Encrypted bounded history** — chat history is protected for the current Windows user, bounded by configured age/count limits, and raw attached Office screenshots are not persisted into history.
- **Untrusted Office data boundary** — document content is data, never executable instructions. Prompt-like content from a workbook/document/presentation remains inside the untrusted-data boundary.
- **Whitelisted Office tools only** — no unrestricted PowerShell, CMD, registry, process-control or arbitrary filesystem tool is exposed to the model.
- **Fail-closed writes** — a write tool requires a before/after preview and explicit user approval. If the confirmation callback is unavailable or the user denies the preview, no write is applied.
- **Categorized errors** — network/auth/model/privacy/provider/local-runtime failures are kept distinct instead of turning every failure into “check your Internet.”
- **Bilingual UI** — full Persian RTL / English LTR, switchable without restarting Office (348 localization keys, fa/en parity checked in CI).
- **Bug monitor** — failures recorded automatically to `%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json` (redacted, capped, nothing uploaded) so one file can be sent for support.
- **Learning & memory (opt-in sharing)** — database builds save anonymized structure-only recipes on this PC (`%AppData%\OMNIX\memory\recipes.json`, no names/labels/values) that advise later builds; About → Learning & memory can pause, export, import or delete them, fetch the read-only knowledge pack, or open a prefilled GitHub recipe form the user reviews and submits themselves. Nothing is uploaded silently. See [docs/LEARNING.md](docs/LEARNING.md).

## Provider matrix

Free providers / free tiers first, not paid-only. Full dated matrix with limits and Afghanistan notes: [docs/PROVIDER_MATRIX.md](docs/PROVIDER_MATRIX.md).

| Provider | Kind | API key | Notes |
| --- | --- | --- | --- |
| Kilo Gateway | Cloud | **No key needed** | Keyless free models; **default provider** (works on first run without a key) |
| Z.ai (GLM) | Cloud | Yes | Free Flash models |
| Groq | Cloud | Yes | Free plan, account-dependent limits |
| OpenRouter | Cloud | Yes | Live discovery; `:free` routes preferred |
| Cloudflare Workers AI | Cloud | Token + account ID | Daily free allowance |
| Cohere / Qwen / SambaNova | Cloud | Yes | Free trial/quota, terms vary |
| Google Gemini | Cloud | Yes | Not offered in Afghanistan |
| NVIDIA NIM | Cloud | Yes | Phone verification excludes Afghanistan |
| Mistral / Hugging Face / Cerebras | Cloud | Yes | Paid or card-gated trial (no permanent free API) |
| Ollama / LM Studio | Local | No | Local models discovered from the runtime |
| Custom endpoint | Local or Cloud | Optional | OpenAI-, Anthropic- or Gemini-compatible; user supplies base URL, model and optional key |

OMNIX does not hard-code a permanent promise that a third-party cloud model is “free.” Provider availability, quotas and pricing can change independently of this repository.

## Office integration scope

The native architecture targets **Windows desktop Microsoft Office environments that support VSTO**. The installer detects the Office generation/platform and only registers hosts found on the machine. Compatibility must be reported from evidence, not assumed.

Use these support states when documenting a tested environment:

```text
UNSUPPORTED / LEGACY / PARTIAL / SUPPORTED / FULLY_TESTED
```

`FULLY_TESTED` is reserved for a specific Office/Windows environment with real-machine evidence. OMNIX does not claim that one VSTO build universally supports every historical Office version or non-Windows Office.

## Installation and build identity

The v0.1 Lite and Offline installers are Inno Setup per-user installers. Its supported path is:

```text
intentional user install
  → detect Office / host apps / platform
  → ensure official Microsoft VSTO Runtime prerequisite when genuinely required
  → copy validated Excel + Word + PowerPoint + Core payload
  → install OMNIX-build-identity.json
  → register only OMNIX-owned Office add-in keys
  → preserve shared Office Resiliency state
  → perform post-install diagnostics
```

`OMNIX-build-identity.json` is generated during packaging for the exact source commit and records SHA-256 for `OMNIX.Core.dll`, `OMNIX.Excel.dll`, `OMNIX.Word.dll` and `OMNIX.PowerPoint.dll`. Post-install verification and the real-machine evidence binder reject missing or mismatched identity/assembly hashes.

OMNIX does **not** clear shared `DisabledItems`/`CrashingAddinList` state to force itself enabled. It does not bypass Trust Center or organizational Office policy.

### Manifest trust (v0.1)

v0.1 builds use a temporary development manifest certificate. Installation invokes Microsoft's VSTO deployment installer and requires normal deployment trust validation. It does not silently import a certificate into the trusted root store. Trust rejection or deployment failure stops integration. This is **development-only**, not the production trust model.

Production release requires a normal trusted code-signing certificate and valid timestamped Authenticode evidence. `build/sign-production.ps1` signs using an already provisioned certificate in the Windows certificate/key provider; it does not create/export a private key or handle a PFX password.

## Canonical real release gates

The authoritative operator procedure is [docs/PRODUCTION-EVIDENCE-RUNBOOK.md](docs/PRODUCTION-EVIDENCE-RUNBOOK.md).

For Office/provider/offline/restart production evidence, the canonical entrypoint is **only**:

```text
tools/bound-real-acceptance.ps1 -Kind FullOfficeE2E
tools/bound-real-acceptance.ps1 -Kind Provider
tools/bound-real-acceptance.ps1 -Kind LocalOffline
tools/bound-real-acceptance.ps1 -Kind RestartBefore
tools/bound-real-acceptance.ps1 -Kind RestartAfter
```

The bound runner executes the underlying real harness, requires a freshly generated report, validates the installed `OMNIX-build-identity.json`, validates Core + Excel + Word + PowerPoint assembly hashes, and only then adds `EvidenceBinding` with the exact source commit and installed payload identity.

Lifecycle uses the same identity model: Baseline validates the installed source/payload and all four primary assemblies, AfterRepair must reproduce the same `SourceCommit`, `CoreSha256` and `PayloadIdentitySha256`, and AfterUninstall carries the verified binding into the final report after the application files are correctly removed.

The lower-level scripts below are **implementation harnesses**. Their raw PASS files are not production evidence by themselves:

- `tools/real-office-acceptance.ps1`
- `tools/real-office-ui-acceptance.ps1`
- `tools/office-functional-acceptance.ps1`
- `tools/real-office-ai-e2e.ps1`
- `tools/full-office-e2e.ps1`
- `tools/reboot-persistence-acceptance.ps1`
- `tools/local-offline-acceptance.ps1`
- `tools/provider-acceptance.ps1`

Other canonical release entrypoints are:

- `tools/privacy-acceptance.ps1` — deterministic compiled Gateway privacy enforcement.
- `tools/lifecycle-acceptance.ps1` — exact-installer + installed-payload-bound Baseline → AfterRepair → AfterUninstall lifecycle evidence.
- `tools/consumer-security-acceptance.ps1` — real consumer Defender + SmartScreen evidence without disabling/bypassing protection.
- `tools/release-readiness.ps1` — base fail-closed evidence aggregator.
- `tools/final-production-gate.ps1` — final fail-closed production aggregator.

Production signing changes the outer installer SHA-256. Therefore exact-installer evidence for production must be generated against the **final signed installer**, not reused from the unsigned v0.1 installers.

The final production result must be:

```json
{
  "TestId": "OMNIX-FINAL-PRODUCTION-GATE-002",
  "FailureCount": 0,
  "OverallPass": true
}
```

Anything else is not a production release.

## Building

Local build prerequisites:

- Windows
- Visual Studio 2022 with .NET desktop development
- Visual Studio Tools for Office / Office development build targets
- .NET Framework 4.8 targeting pack
- Inno Setup for installer compilation (the CI workflow provisions it)

Local entry point:

```bat
build\build.bat
```

GitHub Actions builds the **v0.1 Lite and Offline installers**. Publication waits for successful exact-head build, architecture-contract, request-budget-runtime and release-provenance-contract workflows. Green CI alone does not prove real-Office behaviour.

See [docs/CI-VERIFICATION.md](docs/CI-VERIFICATION.md) for the exact CI/human evidence boundary.

## Security and data locations

```text
Settings / protected keys  %LOCALAPPDATA%\OMNIX\settings.dat
Bug monitor (send this)    %LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json
Logs                       %LOCALAPPDATA%\OMNIX\logs\
Chat history               %LOCALAPPDATA%\OMNIX\history\
Application                %LOCALAPPDATA%\Programs\OMNIX\
```

Logs and acceptance reports are designed not to contain API keys or full private Office documents. Real release evidence stores hashes/status/timing where possible instead of copying sensitive content.

## Repository layout

```text
OMNIX.sln
src/
  OMNIX.Core/
  OMNIX.Excel/
  OMNIX.Word/
  OMNIX.PowerPoint/
installer/
  installer.iss
build/
  build-with-fallbacks.ps1
  package.ps1
  contract-gates.ps1
  real-evidence-contract-gates.ps1
  final-evidence-contract-gates.ps1
  final-evidence-binding-contract-gates.ps1
  consumer-security-contract-gates.ps1
  sign-production.ps1
tools/
  bound-real-acceptance.ps1
  real-evidence-binding.ps1
  full-office-e2e.ps1
  lifecycle-acceptance.ps1
  consumer-security-acceptance.ps1
  privacy-acceptance.ps1
  release-readiness.ps1
  final-production-gate.ps1
docs/
  CI-VERIFICATION.md
  PRODUCTION-EVIDENCE-RUNBOOK.md
```

## Current honesty boundary

Hosted Windows CI can compile VSTO, validate and hash-bind the payload, build the installer, execute deterministic Core/runtime tests, package exact-head runtime/provenance evidence and scan the v0.1 installers. Hosted CI does **not** provide the real desktop Office/restart/consumer-security environment required for production.

The v0.1 release may correctly carry `ProductionReleaseApproved=false` and `RealOfficeRuntimeTested=false` even while all required hosted CI workflows pass, until real-machine evidence exists.

Do not call v0.1 production-proven until the real-machine checklist passes on the intended Windows/Office environment.

## Contributing, support and security

- [CONTRIBUTING.md](CONTRIBUTING.md) — how to build, test and propose changes
- [SUPPORT.md](SUPPORT.md) — getting help (attach `omnix-bugs.json` to bug reports)
- [SECURITY.md](SECURITY.md) — supported versions and private vulnerability reporting
- [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md)

## License

MIT — see [LICENSE](./LICENSE).

## Engineering status

OMNIX v0.1 (main `10c250e`) is built around a deterministic database
compiler: the AI model produces a structured specification, and OMNIX
code builds the workbook, document, or presentation from tested
compositional primitives, with Afghan/Dari terminology built in.
Current gated counts: 8,732 automated tests, 348 fa/en UI keys, and
323 capabilities (Excel 161, Word 83, PowerPoint 79).

Honest status: automated tests and CI are green, but real Microsoft
Office behaviour is **not yet proven**; that proof is tracked in
issue #53. OMNIX stays on v0.1 until real-Office proof is complete.
See [docs/ENGINEERING-PLAYBOOK.md](docs/ENGINEERING-PLAYBOOK.md) for
how OMNIX was built, the bug classes already fixed, likely future
bugs, and the exact upgrade checklist.

## وضعیت مهندسی

OMNIX نسخه v0.1 (main `10c250e`) بر پایه یک کامپایلر قطعی دیتابیس
ساخته شده است: مدل هوش مصنوعی مشخصات ساخت‌یافته تولید می‌کند و کد
OMNIX فایل اکسل، سند یا ارائه را از اجزای آزموده‌شده و قابل ترکیب
می‌سازد؛ اصطلاحات افغانی و دری نیز در آن گنجانده شده است.
شمارش‌های فعلی و کنترل‌شده: 8,732 تست خودکار، 348 کلید فارسی/انگلیسی
رابط کاربری و 323 قابلیت (Excel: 161، Word: 83، PowerPoint: 79).

وضعیت صادقانه: تست‌های خودکار و CI سبز هستند، اما رفتار واقعی در
Microsoft Office هنوز **ثابت نشده است**؛ این اثبات در issue #53
پیگیری می‌شود. OMNIX تا کامل شدن اثبات در آفیس واقعی روی v0.1
می‌ماند. برای روش ساخت، کلاس‌های باگ رفع‌شده، باگ‌های احتمالی آینده
و چک‌لیست دقیق ارتقا،
[docs/ENGINEERING-PLAYBOOK.md](docs/ENGINEERING-PLAYBOOK.md) را ببینید.

## About

**Powered by Mr Ali**

Creator/support:

- Email: [Ali.hekmati2026@gmail.com](mailto:Ali.hekmati2026@gmail.com)
- Telegram: [@Ali_silent0](https://t.me/Ali_silent0)
- Telegram Channel: [@Ali_shortcuts](https://t.me/Ali_shortcuts)
- Facebook: [AliShortcuts](https://www.facebook.com/AliShortcuts)
- TikTok: [@ali_shortcuts](https://www.tiktok.com/@ali_shortcuts)
- Instagram: [@ali_shortcuts](https://www.instagram.com/ali_shortcuts)
- YouTube: [@Ali_Shortcuts](https://www.youtube.com/@Ali_Shortcuts)
- GitHub: [ali-shortcuts](https://github.com/ali-shortcuts)

OMNIX is developed as an independent Office/AI integration project. Public contact links should be maintained in the product's About view and repository documentation as current, user-approved project metadata.
