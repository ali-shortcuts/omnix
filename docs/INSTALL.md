# OMNIX — Install Guide (with troubleshooting)

## What you need

- Windows 10/11
- Microsoft Office (Click-to-Run or MSI, 2013 or newer, x86 or x64 — detected automatically)
- A free-first provider (Kilo keyless, Z.ai, Groq, OpenRouter…) or your own API key, **or** a local AI server (Ollama / LM Studio)

## Install

1. Download the installer: **Lite** (default, small; downloads the Microsoft VSTO runtime only if missing, after your consent, with hash + signature verification) or **Offline** (larger, runtime bundled, for USB/no-internet installs).
2. Run it normally as the user who uses Office — **not** "Run as administrator" and not for all users. OMNIX is a per-user install; Setup refuses admin/all-users mode because the registration would land under the wrong account and the tab would never appear. If SmartScreen shows **"Windows protected your PC"**: click *More info* → *Run anyway* (see honesty note in README — the temporary self-signed certificate causes this; a real Authenticode certificate removes it).
3. Close Office if it is running, then finish the installer.
   - If the **VSTO Runtime** is missing, it is downloaded from Microsoft and installed — this is the only step that may show an Administrator prompt.
4. Open Excel (or Word / PowerPoint). If Office asks whether to trust/install OMNIX the first time, choose **Install** — that pending trust prompt is not a failed install (Setup exit code 11). You will find the **OMNIX** tab right after **Home**, selected automatically.
5. Click **Open Workspace** — the docked panel opens on the right side of your document.
6. Open **Settings** in the panel:
   - The default provider is **Kilo Gateway (keyless)** — it works on first run with no API key. To use another provider, choose it, paste your API key (stored DPAPI-encrypted), and click **Test connection**.
   - Privacy Mode: `Local Only`, `Cloud Allowed` (fresh-install default), or `Ask before sending`. Existing explicit choices are preserved on upgrade.
7. Chat! The bottom bar shows exactly what the AI currently "sees" of your document.

## Uninstall

Start Menu → OMNIX → Uninstall OMNIX. It removes the Microsoft VSTO deployment (ClickOnce cache / inclusion-list entry), every OMNIX registry registration (canonical, legacy and duplicate keys), the maintenance task, and — for development builds only — the exact self-signed development certificate from your current-user stores; after your confirmation it also deletes settings and history. A production/CA publisher certificate is never removed, and Office Resiliency/DisabledItems are left untouched. Anonymized learning recipes in `%AppData%\OMNIX\memory` survive uninstall.

## Troubleshooting

| Symptom | Likely cause / fix |
| --- | --- |
| OMNIX tab does not appear | 1) Check `%LOCALAPPDATA%\OMNIX\logs\startup-debug.log` and `install-debug.log`. 2) Office may have silently disabled a previously broken add-in: File → Options → Add-ins → Manage: Disabled Items → enable OMNIX (the installer does not clean Disabled Items automatically). 3) VSTO Runtime missing — rerun the installer. |
| "This mode only works with local AI" | Privacy Mode is *Local Only* but a cloud provider is selected. Switch to Ollama/LM Studio or change Privacy Mode. |
| "The provider rejected the API key" | AUTH_ERROR — re-enter the key in Settings and Test connection. |
| "Model is not available" | MODEL_ERROR — press *Load models* and pick a model the provider offers. |
| Request always times out | TIMEOUT — pick a faster model, or check local server ports (Ollama 11434 / LM Studio 1234). |
| "…does not support image analysis" | That provider/model cannot accept images. Use Gemini or a Vision-capable model for image questions. |
| Panel feels frozen during long answers | It should not — if a stream hangs, press **Stop** (a real HTTP cancellation). |
| Chat history missing after reopening a file | History is stored per document name; unnamed/new documents use a shared "unnamed" slot. |

## Data locations

| What | Where |
| --- | --- |
| Settings + encrypted keys | `%LOCALAPPDATA%\OMNIX\settings.dat` |
| Logs + bug monitor | `%LOCALAPPDATA%\OMNIX\logs\` — send `omnix-bugs.json` complete when reporting a problem |
| Chat history | `%LOCALAPPDATA%\OMNIX\history\*.json` |
| Program files | `%LOCALAPPDATA%\Programs\OMNIX` |

## راهنمای سریع فارسی

۱. نصب‌کنندهٔ **Lite** (`OMNIX-Setup-0.1-Lite.exe`، پیش‌فرض و سبک) یا **Offline** (`OMNIX-Setup-0.1-Offline.exe`، برای بدون اینترنت) را دانلود و اجرا کنید.
۲. اگر ویندوز هشدار SmartScreen داد: More info → Run anyway.
۳. برنامه‌های Office را ببندید و نصب را تمام کنید. در صورت نبود VSTO Runtime، فقط همان مرحله ممکن است اجازهٔ Administrator بخواهد.
۴. Excel/Word/PowerPoint را باز کنید — تب **OMNIX** بعد از تب Home است.
۵. دکمهٔ **Open Workspace** را بزنید — پنل کنار سند باز می‌شود (نه تمام‌صفحه).
۶. در تب Settings پرووایدر و کلید API را وارد و تست کنید. ارائه‌دهندهٔ پیش‌فرض Kilo است و کلید نمی‌خواهد؛ حالت حریم خصوصی پیش‌فرض در نصب تازه «Cloud Allowed» است.
۷. برای عیب‌یابی، لاگ‌ها در `%LOCALAPPDATA%\OMNIX\logs` هستند.

نکتهٔ صداقت: تا زمان امضای واقعی (Authenticode) هشدار SmartScreen ممکن است دیده شود و این در README صادقانه ذکر شده است.
