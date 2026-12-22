# OMNIX Architecture — Layer Map (spec Section 3 → code)

| Spec layer | What it does | Where in code |
| --- | --- | --- |
| 1 — Office Host Layer | Three separate VSTO projects (VSTO does not support multi-host in one project) | `src/OMNIX.Excel`, `src/OMNIX.Word`, `src/OMNIX.PowerPoint` (`ThisAddIn.*`) |
| 2 — Ribbon & Task Pane | Ribbon XML per host (`insertAfterMso="TabHome"`), `CustomTaskPanes.Add` + `ElementHost` (WinForms⇄WPF bridge), docked RIGHT, 560 DIP default (responsive, host/DPI-aware, user width remembered), per-window panes | `OmnixRibbon.xml/.cs`, `*TaskPaneService.cs`, `src/OMNIX.Core/Ui/TaskPaneHostControl.cs` |
| 3 — OfficeContextEngine | Per-host adapters produce the shared `OfficeContext` | `src/OMNIX.Core/Context/*` (`ExcelHostAdapter`, `WordHostAdapter`, `PowerPointHostAdapter`, `OfficeContext`; each adapter also implements `IDocumentSearchProvider` — bounded native `search_document` via Excel `Range.Find` values+formulas, Word `Range.Find` snippets, PowerPoint `TextRange.Find` shapes/tables/notes) |
| 4 — Context Limiter | `TokenEstimator` + `Chunker` + `Summarizer`; never sends a whole workbook unfiltered | `src/OMNIX.Core/ContextLimiter/ContextLimiter.cs` |
| 5 — AI Gateway | Single entry point; UI never touches providers; free-first routing (keyless Kilo default; local Ollama/LM Studio when preferred/available); privacy enforcement; tool loop | `src/OMNIX.Core/AiGateway/AiGateway.cs`, `PrivacyGate.cs` (incl. `ProviderRouter`) |
| 6 — Provider Adapters | Normalized I/O for every provider | `src/OMNIX.Core/AiGateway/Adapters/` (`Gemini`, `Groq`, `OpenRouter`, `Ollama`, `LmStudio`, `CustomOpenAiCompatible`, `CompatiblePreset`, `Cloudflare`, `Cerebras`, `HuggingFace`, `Mistral`) — see [PROVIDER_MATRIX.md](PROVIDER_MATRIX.md), `Http/OpenAiCompatibleClient.cs`, `Http/SseLineReader.cs` |
| 7 — Tool Executor | EXACT whitelist from the spec; write tools previewed + confirmed; native undo | `src/OMNIX.Core/Tools/Tools.cs` (`ToolNames`), `ToolExecutor.cs` |
| 7.5 — Privacy Mode | LocalOnly / CloudAllowed (fresh-install default; existing explicit choices preserved) / AskBeforeSending, enforced in the Gateway BEFORE cloud calls | `AiGateway/PrivacyGate.cs` + Settings UI |
| 8 — Storage | DPAPI-encrypted `settings.dat` (cross-process watcher + three-way merge-on-save under a named mutex, so Excel/Word/PowerPoint stay in sync); DPAPI-protected bounded chat history and change journal | `src/OMNIX.Core/Settings/SettingsManager.cs`, `Storage/ChatStorage.cs` |
| 9 — Diagnostics | `ErrorCode` enum exactly as specified; categorized errors with fix hints; redacted file logs + bug monitor (`%LOCALAPPDATA%\OMNIX\logs\omnix-bugs.json`, see [DIAGNOSTICS.md](DIAGNOSTICS.md)) | `src/OMNIX.Core/Errors/OmnixErrors.cs`, `Logging/Logger.cs` |

## Installer flow (spec Section 4 → `installer/installer.iss`)

1. Detect Office bitness: ClickToRun `Configuration\Platform` → MSI folder fallback.
2. Detect installed hosts and versions (16.0 / 15.0) — register only what exists.
3. Check VSTO Runtime in both registry views (x64 Office ⇒ x64 runtime required).
4. Per-user copy to `%LOCALAPPDATA%\Programs\OMNIX` (no admin).
5. Clean previous install: program folder and OMNIX-owned `Addins\OMNIX` keys only. Shared Office `Resiliency\DisabledItems`/`CrashingAddinList` state is **preserved unchanged** — OMNIX never clears it to force itself enabled.
6. VSTO Runtime only if genuinely missing: **Lite** downloads it from Microsoft after consent (SHA-256 + Authenticode checked); **Offline** bundles it. This is the only step that may show an Administrator prompt.
7. Deployment trust goes through Microsoft's VSTO deployment installer with normal trust validation. The installer does **not** silently import a certificate into `TrustedPublisher`/`Root`; trust rejection stops integration. (v0.1 uses a temporary development manifest certificate — development-only, not the production trust model.)
8. Write the canonical versionless `HKCU\Software\Microsoft\Office\{host}\Addins\OMNIX` with `LoadBehavior=3` + `Manifest=file:///…|vstolocal`, only for hosts found on the machine. Legacy versioned OMNIX keys are cleanup-only.
9. Verify by reading back every value and the installed `OMNIX-build-identity.json` hashes → `install-debug.log`; post-install verification failure returns exit code `10`.

## Request lifecycle (UI → answer)

```
User message
  → WorkspaceController: history + OfficeContext via adapter
  → ContextLimiter: caps (cells/chars/tokens) + UntrustedData.Wrap
  → AiGateway.ChatAsync:
       ProviderRouter.Resolve (preferred local when available, else selected provider; fresh-install default Kilo keyless)
       PrivacyGate.EnsureAllowedAsync (BEFORE any cloud call)
       IProviderAdapter.SendAsync (SSE stream, CancellationToken honored)
       RetryPolicy (bounded backoff on NETWORK; never timeout) → exact inline error, selected model stays (no failover/switch dialog)
       ToolCallParser: ```omnix_tool blocks → ToolExecutor (whitelist, preview+confirm for writes)
  → ChatBubble: streaming markdown render (tables, highlighted code, monospace formulas)
```

## Decisions consciously made (per spec 4.4 / section 11)

- Ribbon tab placed **after Home** (`insertAfterMso="TabHome"`), keytip `OX`.
- Theme default **Dark** (black background); full Persian RTL / English LTR UI (334 localization keys, fa/en parity gated in CI), switchable without restarting Office.
- Privacy default on fresh install is **CloudAllowed** so the keyless default provider works immediately; `LocalOnly` and `AskBeforeSending` remain available and existing explicit choices are preserved on upgrade. Enforcement is in the Gateway before any cloud call.
- Tool protocol: native function-calling where the provider supports it, with a portable fenced-block fallback so weak/free models work the same way. Write tools are whitelisted, previewed and confirmed (Ask/Plan/Edit modes), and journalled for per-change accept/reject.
