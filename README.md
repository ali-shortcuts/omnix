<div align="center">

# 🧠 OMNIX

### **AI inside Microsoft Office — native, precise, and built to do real work.**

**Excel · Word · PowerPoint**

[![Release](https://img.shields.io/github/v/release/ali-shortcuts/omnix?label=release&color=0f766e)](https://github.com/ali-shortcuts/omnix/releases/tag/v0.4)
[![CI](https://img.shields.io/github/actions/workflow/status/ali-shortcuts/omnix/build.yml?branch=main&label=Windows%20CI&color=2563eb)](https://github.com/ali-shortcuts/omnix/actions)
[![License](https://img.shields.io/github/license/ali-shortcuts/omnix?color=7c3aed)](LICENSE)
[![Platform](https://img.shields.io/badge/platform-Windows%20%7C%20Office-0ea5e9)](#requirements)

**[⬇ Download OMNIX v0.4](https://github.com/ali-shortcuts/omnix/releases/tag/v0.4)** ·
[Engineering playbook](docs/ENGINEERING-PLAYBOOK.md) ·
[Documentation](docs/README.md) ·
[Report a bug](https://github.com/ali-shortcuts/omnix/issues/new/choose)

</div>

---

> [!IMPORTANT]
> **Release status: v0.4.** OMNIX passes **90,492 tests** locally; a full green Windows CI run for this build and real desktop Excel, Word, and PowerPoint validation are still pending, tracked in [issue #53](https://github.com/ali-shortcuts/omnix/issues/53). Version numbers are always **exactly two numbers** — the version moves only on an owner-approved release, and v1.0 waits for complete real-Office proof.

## ✨ What is OMNIX?

OMNIX is a native **C# / WPF / VSTO** add-in that puts an AI workspace directly inside Microsoft Office. It is not a web page squeezed into a sidebar and it does not depend on a browser, Node.js, or simulated mouse clicks.

You ask in plain language. OMNIX reads the relevant Office context, plans the work, shows a preview before writing, executes through whitelisted native Office tools, and verifies the result.

| Host | What OMNIX can do |
| --- | --- |
| 📗 **Excel** | Build complete databases, tables, formulas, validation, charts, pivots, summaries, and formatted workbooks |
| 📘 **Word** | Draft and revise documents, official letters, minutes, tables, styles, headers, footers, comments, and reviews |
| 📙 **PowerPoint** | Build structured decks, slides, layouts, tables, charts, notes, shapes, and transitions |

## 🚀 Download

| Installer | Size | Best for |
| --- | ---: | --- |
| **[OMNIX-Setup-0.4-Lite.exe](https://github.com/ali-shortcuts/omnix/releases/tag/v0.4)** | **4,801,368 bytes (~4.8 MB)** | Most users with internet access |
| **[OMNIX-Setup-0.4-Offline.exe](https://github.com/ali-shortcuts/omnix/releases/tag/v0.4)** | **46,450,775 bytes (~46.5 MB)** | Offline or USB installation; everything bundled |
| `SHA256SUMS.txt` | — | Verify both installers |

### Install in four steps

1. Close Excel, Word, and PowerPoint.
2. Run the installer.
3. If Windows asks for a restart, restart and run Setup again.
4. Open Office and look for the **OMNIX** tab.

### One-line install (PowerShell)

Close Excel, Word, and PowerPoint, open PowerShell, and run:

```powershell
irm https://raw.githubusercontent.com/ali-shortcuts/omnix/main/install.ps1 | iex
```

The script ([`install.ps1`](install.ps1)) downloads the Lite
installer from the latest release, verifies its SHA-256 against
that release's `SHA256SUMS.txt`, and runs it only when the hash
matches. After this first install you never need the command
again: updates happen inside OMNIX — the **Update** badge at the
top of the pane downloads the new Lite installer, verifies its
SHA-256, and starts it.

> [!TIP]
> Lite downloads the Microsoft VSTO runtime only when it is missing, after consent and SHA-256/Authenticode checks. Offline already contains the runtime, which is why it is larger.

> [!NOTE]
> OMNIX is a **Preview**: every empty chat shows the Preview badge.
> **Check for updates** sits at the top of the pane — a background
> auto-check shows an Update badge when a newer release exists, and
> one click downloads the Lite installer, verifies its SHA-256, and
> starts it. The ☰ menu also holds a categorized, searchable
> **Tools** panel with every OMNIX capability.

## 💪 Why OMNIX is different

### 🎯 The model plans. Deterministic code builds.

Weak models often fail when asked to invent hundreds of cells, addresses, and formulas. OMNIX removes that burden:

```text
Your request
    ↓
AI produces a compact, structured specification
    ↓
OMNIX validates and repairs the specification
    ↓
Tested code builds sheets, tables, formulas, and formatting
    ↓
OMNIX reads the result back and verifies it
```

The result is cleaner, faster, and far more reliable — even with a small or free model.

### 🧩 Built from powerful primitives

OMNIX does not depend on one fixed template for every possible request. It combines tested building blocks such as customers, suppliers, products, inventory, sales, purchases, payments, employees, attendance, appointments, orders, documents, approvals, and government registers.

That means an unfamiliar database can still be composed from known, verified parts.

### 🇦🇫 Afghan business knowledge, built in

OMNIX understands real Afghan working patterns and terminology, including fuel stations, gold shops, grocery stores, pharmacies, mobile shops, restaurants, schools, clinics, attendance and payroll, correspondence registers, warehouses, and government offices.

It handles Jalali dates, AFN and USD separation, local headings, right-to-left layout, sale-rate snapshots, stock movement, partial payments, returns, and cancelled records without rewriting history.

### 🛡️ Safe by design

- **Preview before writing** — see the change before OMNIX applies it.
- **Whitelisted tools only** — no unrestricted shell, registry, or filesystem access for the model.
- **Privacy modes** — `Local Only`, `Cloud Allowed`, or `Ask Before Sending`.
- **Protected keys** — API keys are protected for the current Windows user with DPAPI.
- **Untrusted document boundary** — document text is data, never executable instructions.
- **Targeted document search** — the model can search the active workbook, document, or presentation for a name, value, clause, or formula and get bounded locations/snippets instead of guessing from a partial extract.
- **Reversible work** — journalled changes, accept/reject review, and guarded undo where Office allows it.
- **Bug monitor** — failures are recorded locally in one sendable JSON file; nothing is uploaded automatically.

## 📊 OMNIX v0.4 at a glance

| Measure | Current value |
| --- | ---: |
| Automated tests | **90,492 tests** |
| Office capabilities | **340** |
| Excel capabilities | **163** |
| Word capabilities | **98** |
| PowerPoint capabilities | **79** |
| UI localization | **412 localization keys** |
| UI languages | Persian RTL / English LTR |
| Lite installer | **Size published with the v0.4 release** |
| Offline installer | **Size published with the v0.4 release** |

The interface is fully selectable: Persian shows Persian with correct right-to-left layout; English shows English with correct left-to-right layout. Switching does not require restarting Office.

## 🤖 Providers: free first

OMNIX is designed to work without forcing a paid subscription.

| Route | Examples |
| --- | --- |
| **Keyless / free-first cloud** | Kilo Gateway, Z.ai GLM, Groq, OpenRouter free routes, Cloudflare Workers AI |
| **More cloud providers** | Cohere, Qwen, SambaNova, Google Gemini, NVIDIA NIM, and others |
| **Local AI** | Ollama and LM Studio |
| **Custom endpoint** | OpenAI-compatible, Anthropic-compatible, or Gemini-compatible |

Provider quotas, regional availability, and pricing can change. OMNIX treats “free” as a live provider condition, not a permanent promise. See the dated [provider matrix](docs/PROVIDER_MATRIX.md).

## 🗄️ Databases that arrive finished

Ask for a school, clinic, shop, fuel station, payroll system, government register, or a custom database. OMNIX can create:

- clean sheets and native Excel tables;
- bold, readable headers and consistent colors;
- correct number, money, phone, and date formats;
- drop-down validation and lookup formulas;
- totals, balances, stock, and summary metrics;
- frozen panes, print setup, tab colors, and RTL/LTR sheet direction;
- live progress on the document itself, elapsed seconds in chat, Ctrl+C stops;
- a final verification pass before it calls the work done.

Sample rows are clearly marked as examples. OMNIX does not invent prices, salary rates, tax rates, or government thresholds.

## 🐞 If something goes wrong

OMNIX records install, load, provider, tool, and runtime failures in:

```text
%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json
```

The installer creates this file even if the add-in never loads. API keys, prompts, and document content are not stored. Inside OMNIX, open **About → Bug monitor → Save complete bug report (JSON)** and attach the file to a [bug report](https://github.com/ali-shortcuts/omnix/issues/new/choose).

See [diagnostics](docs/DIAGNOSTICS.md) for details.

## 🧭 How it works

```text
Microsoft Office
  Excel · Word · PowerPoint
            │
            ▼
Native OMNIX ribbon + docked WPF workspace
            │
            ▼
Structured Office context + privacy gate
            │
            ▼
AI gateway: local, cloud, or custom provider
            │
            ▼
Whitelisted tools + preview + confirmation
            │
            ▼
Native Office execution + read-back verification
```

Each Office window keeps its own workspace, provider state, cancellation token, privacy consent, and conversation context.

## ✅ Honest status

**Proven:** deterministic database logic, capability registry and dispatch, provider routing, installer lifecycle, packaging, security gates, localization parity, and **90,492 tests** in automated Windows and Linux CI.

**Not yet proven:** the complete experience inside real desktop Microsoft Office on a user machine. That is exactly what [issue #53](https://github.com/ali-shortcuts/omnix/issues/53) tracks. OMNIX will not claim production proof from CI alone.

The full engineering record — how OMNIX was built, the bug classes already fixed, likely future bugs, and the exact upgrade checklist — is in the **[Engineering Playbook](docs/ENGINEERING-PLAYBOOK.md)**.

<details>
<summary><strong>🔐 Production proof entrypoints</strong></summary>

Production evidence is bound to the installed `OMNIX-build-identity.json` and must be generated against the final signed installer. The canonical entrypoints are:

```text
tools/bound-real-acceptance.ps1 -Kind FullOfficeE2E
tools/bound-real-acceptance.ps1 -Kind Provider
tools/bound-real-acceptance.ps1 -Kind LocalOffline
tools/bound-real-acceptance.ps1 -Kind RestartBefore
tools/bound-real-acceptance.ps1 -Kind RestartAfter
tools/final-production-gate.ps1
```

Lower-level scripts are implementation harnesses; their raw PASS files are not production evidence by themselves. See the [production evidence runbook](docs/PRODUCTION-EVIDENCE-RUNBOOK.md).

</details>

## 🛠️ Build from source

Requirements:

- Windows
- Visual Studio 2022 with .NET desktop development
- Visual Studio Tools for Office
- .NET Framework 4.8 targeting pack
- Inno Setup for installer compilation

```bat
build\build.bat
```

Start with the [documentation index](docs/README.md), [architecture](docs/ARCHITECTURE.md), [database engine](docs/DATABASE-ENGINE.md), and [CI verification boundary](docs/CI-VERIFICATION.md).

## 📁 Repository map

| Path | Purpose |
| --- | --- |
| `src/` | Shared core and Excel, Word, PowerPoint add-ins |
| `installer/` | Windows installer and prerequisite handling |
| `build/` | Packaging, contract gates, and release evidence |
| `tools/` | Diagnostics and real-machine acceptance |
| `docs/` | Architecture, playbook, and operating guides |
| `.github/workflows/` | Automated builds/tests and security checks |

## 🤝 Contributing and support

- [Contributing](CONTRIBUTING.md)
- [Support](SUPPORT.md)
- [Security policy](SECURITY.md)
- [Code of conduct](CODE_OF_CONDUCT.md)

## 📄 License

MIT — see [LICENSE](LICENSE).

---

<div align="center">

## 👤 About

### **Powered by Mr Ali**

Created and developed by **Mr Ali**, an independent developer building practical digital tools, automation solutions, and useful projects.

[Email](mailto:Ali.hekmati2026@gmail.com) ·
[Telegram](https://t.me/Ali_silent0) ·
[Telegram Channel](https://t.me/Ali_shortcuts) ·
[Facebook](https://www.facebook.com/AliShortcuts) ·
[TikTok](https://www.tiktok.com/@ali_shortcuts) ·
[Instagram](https://www.instagram.com/ali_shortcuts) ·
[YouTube](https://www.youtube.com/@Ali_Shortcuts) ·
[GitHub](https://github.com/ali-shortcuts)

**OMNIX — AI that works where your work already lives.**

</div>
