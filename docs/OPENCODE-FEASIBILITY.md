# OpenCode (Zen / Console / SDK) feasibility for OMNIX

Date: 2026-12-19. Research only; no code was changed for this document.
Every external claim below is cited. Prices and model lists change; re-verify
before shipping anything based on this page.

## Decision

**ADD — narrowly.** Add **OpenCode Console pay-as-you-go** (the service
formerly called **OpenCode Zen**) as one more bring-your-own-key (BYOK)
provider preset, using the user's own Console API key and prepaid balance.
This is officially supported outside OpenCode's own client: OpenCode's docs
say "Console works with coding agents other than OpenCode" and instruct
third-party harnesses to "use an API key and the base URLs below"
(https://opencode.ai/docs/console/harnesses). The models page states the
design goal explicitly: "Have **no lock-in**: use Console with any coding
agent, or use another provider with OpenCode"
(https://opencode.ai/docs/console/models).

**DO NOT ADD** the following, because they do not genuinely work from OMNIX
within OpenCode's terms:

1. **Free-tier chat models** (e.g. `big-pickle`, `deepseek-v4.1-flash-free`,
   `mimo-v2.6-flash-free`). They are locked to OpenCode's own client:
   "Free-tier chat models are only available from within OpenCode. Other
   harnesses receive HTTP `403` for those models, even with a Console API
   key" (https://opencode.ai/docs/console/harnesses; same statement at
   https://opencode.ai/docs/console/api/inference). OMNIX must filter these
   out of its model list and must never advertise OpenCode as a free provider.
2. **The OpenCode SDK as an embedded agent** (see "SDK" below). It is legal
   (MIT) but is a TypeScript in-process coding-agent host; embedding it in a
   C#/WPF/VSTO add-in would require a Node/Bun sidecar, add heavy weight,
   and duplicate OMNIX's own agent loop. Model access does not need it.
3. **OpenCode Go as a marketed preset, for now.** Go ($10/month, Go Plus
   $40/month, Go Teams $20/member/month;
   https://opencode.ai/docs/console/go) also works from other harnesses via
   `https://opencode.ai/inference/go` (https://opencode.ai/docs/console/harnesses),
   but its docs scope it to coding-agent traffic: "OpenCode Go is designed
   for OpenCode and other coding agents that produce similar types of
   requests. Traffic is monitored for abuse… Your client should: 1. Send
   typical coding agent traffic" (https://opencode.ai/docs/console/go).
   OMNIX traffic is Office-document agent traffic, not coding-agent traffic,
   so Go should only be added after OpenCode confirms that use, or left to
   users who configure it themselves via Custom Provider. The pay-as-you-go
   Inference API, by contrast, is documented as a general API for scripts
   and integrations (https://opencode.ai/docs/console/api/inference), with
   no coding-traffic condition stated.

Priority note: this is a **paid** provider, so under OMNIX's free-first
policy it is a convenience preset (one key, many models), not a headline
free provider. It should never be auto-selected over a free/local provider,
and a failure must never silently fall back to it.

## What OpenCode Zen is now

- Zen was renamed: as of December 2026 the official docs call the service
  **OpenCode Console** models / pay-as-you-go, and the old Zen URLs redirect
  to Console pages (secondary report, 2026-12-17:
  https://www.turboai.dev/blog/opencode-zen-guide). Current official docs
  never use the Zen name (https://opencode.ai/docs/console/models). OMNIX UI
  should say "OpenCode Console" and may add "(formerly Zen)" once for
  recognition. Do not build on the legacy `https://opencode.ai/zen/v1/...`
  paths; use the documented `/inference` paths below.
- It is a curated, pay-as-you-go model gateway: "OpenCode Console provides a
  list of models tested and verified by the OpenCode team. Sign in and add
  credits to use them with OpenCode, or create an API key for another coding
  agent" and "You are charged per request and can add credits to your
  account" (https://opencode.ai/docs/console/models).
- Billing is prepaid credits per workspace: "Console is free for any team
  size, with no seat fees. You pay only for usage, from prepaid credits",
  a top-up carries "a processing fee of 4.6% + $0.31", and "Paid requests
  fail with HTTP `402` once the balance reaches zero"
  (https://opencode.ai/docs/console/billing).
- Example per-1M-token prices on 2026-12-19 (input/output): DeepSeek V4.1
  Flash 1214 $0.12/$0.48 (60% off promo), GLM 5.3 Flash $0.15/$0.50,
  Qwen3.8 Flash $0.15/$0.47, MiniMax M3 $0.30/$1.20, Claude Sonnet 5.5
  $2.00/$10.00, Claude Opus 5.5 $4.00/$20.00, GPT 6.1 Sol $2.00/$10.00
  (https://opencode.ai/docs/console/models). Several discounts expire
  2026-12-31, so OMNIX must show live catalog prices, not hard-coded ones.
- Privacy: "All our models are hosted in the US and EU. Our providers follow
  a zero-retention policy and do not use your data for model training", with
  named exceptions (e.g. OpenAI/Anthropic/xAI APIs retain 30 days, Google up
  to 55 days) (https://opencode.ai/docs/console/models). OMNIX's privacy
  copy should not claim blanket zero retention.

## Public API: endpoints and auth

Official Inference API (https://opencode.ai/docs/console/api/inference):

| API | Endpoint |
|---|---|
| OpenAI Chat Completions | `POST https://opencode.ai/inference/openai/v1/chat/completions` |
| OpenAI Responses | `POST https://opencode.ai/inference/openai/v1/responses` |
| Anthropic Messages | `POST https://opencode.ai/inference/anthropic/v1/messages` |
| Gemini | `POST https://opencode.ai/inference/google/v1beta/models/<model>:generateContent` |
| Model list | `GET https://opencode.ai/inference/v1/models` |

- Auth is a Console personal or service-account API key as a bearer token:
  "Replace `<token>` with a personal API key or a service account key
  created in the Console. Paid models require the header"
  (https://opencode.ai/docs/console/api/inference). Keys look like
  `oc_sk_...` and are created in the Console under API keys; usage counts
  toward the workspace/member budget (https://opencode.ai/docs/console/harnesses).
- Cross-format translation is official: "Every API serves every paid and Go
  text model: Console sends a request to the model's own endpoint when it
  speaks that API, and translates it otherwise"
  (https://opencode.ai/docs/console/harnesses). So one Chat Completions
  client can call Claude, GPT, Gemini, GLM, Kimi, DeepSeek etc. model IDs.
- Send a stable session header: "Send a stable session ID with every request
  so Console can route a conversation consistently and reuse its prompt
  cache" via `x-opencode-session: ses_...`; it is required for Go and
  recommended generally (https://opencode.ai/docs/console/harnesses).
- The model list is public without a key and workspace-scoped with one:
  "`/inference/v1/models` — OpenCode Models. Every public model without a
  key; with one, the models its workspace can use", in OpenAI list shape
  with extra `type`, `cost`, `capabilities`, `modalities` fields, where
  cost `0` means free (https://opencode.ai/docs/console/api/models).
  **Consequence:** a 200 from `/models` does not prove the key is valid;
  OMNIX's Test model(s) probe must send the key and rely on a real model probe,
  consistent with `docs/PROVIDER_MATRIX.md` diagnostics policy.

## Terms that shape the integration

From the Terms of Use (https://opencode.ai/legal/terms-of-service):

- "You will only use the Services for your own internal use, and not on
  behalf of or for the benefit of any third party."
- Prohibited: "resells, sublicenses, or otherwise makes the Services, or any
  account, API key, credentials, or Credits, available to any third party,
  except as expressly approved by OpenCode in writing."
- Prohibited: "creates, maintains, or uses accounts in bulk, or creates,
  maintains, or uses multiple accounts to circumvent usage limits, access
  restrictions, billing obligations, promotions, suspensions, or any other
  restriction or policy."
- Credits "may not be sold, transferred, or shared."
- Open-source software not provided on a hosted basis is governed exclusively
  by its open-source license, separate from these Terms.

Compliant shape for OMNIX: each user pastes **their own** Console key,
stored like other provider keys (DPAPI per `docs/PROVIDER_MATRIX.md`);
OMNIX ships no shared/bundled key, does not resell or pool access, and does
not rotate accounts/keys to dodge limits. That is the same BYOK pattern as
OpenRouter/Groq presets already in `ProviderRegistry.cs`.

Note on `ali-shortcuts/opencode-multiverse-auth`: its README could not be
retrieved during this research (not indexed in web search; `gh` is not
authenticated in this environment), so nothing here relies on it. Neutral
flag only: any multi-account pooling/rotation approach would sit against
the bulk/multiple-accounts and key-sharing clauses quoted above, so OMNIX
must not integrate account pooling or credential sharing of any kind,
whatever that repo does. No credentials or bypass techniques were looked at
or copied.

## SDK: what it is, and why OMNIX should not embed it

- `@opencode/sdk` is for embedding the **agent**, not for model access:
  "Drive OpenCode from your own scripts, CI jobs and tools. The SDK runs
  OpenCode inside your process, with your config and models, and its typed
  client creates sessions, sends prompts and streams every event"; install
  via `npm i @opencode/sdk` or `bun add @opencode/sdk`
  (https://opencode.ai/sdk). OpenCode's build page separates "Embed it"
  (custom agent product) from "Call models directly… without running
  OpenCode" (https://opencode.ai/docs/build).
- License is permissive: the npm package `@opencode/sdk` (v2.6.4,
  2026-12-18) is MIT-licensed (https://registry.npmjs.org/%40opencode%2Fsdk),
  so third-party embedding is legally allowed. The blocker is engineering,
  not licensing: OMNIX is C#/WPF/VSTO and must stay lightweight and never
  hang Office; a JS agent sidecar adds installer weight and a second agent
  loop for zero model-access benefit, since the HTTPS Inference API above
  already covers model calls.
- There is also a JS model-access package, `@opencode/ai-sdk-provider`,
  which "calls OpenCode models from the AI SDK" using `OPENCODE_API_KEY`
  (https://opencode.ai/docs/console/api/ai-sdk). OMNIX should not take a JS
  dependency for this either; it already has `OpenAiCompatibleClient.cs`.

## Exact integration shape (when implemented)

Reuse the existing preset machinery (`CompatiblePresetAdapter` +
`OpenAiCompatibleClient`, OpenAI mode) with these values:

- Provider id: `opencode`; display name: `OpenCode Console`.
- Base URL: `https://opencode.ai/inference/openai/v1`
  (chat = `POST {base}/chat/completions`, streaming SSE, native tool calls
  as already built by `OpenAiCompatibleClient`).
- Auth: `Authorization: Bearer <user's oc_sk_... key>` (already the OpenAI
  mode behavior). Add extra headers `x-opencode-session: ses_<stable per
  conversation>` and an honest `User-Agent: OMNIX/<version>` (Go docs ask
  clients to "Identify itself with its own user agent… rather than a generic
  SDK or HTTP-library name", https://opencode.ai/docs/console/go; good
  practice for pay-as-you-go too). Never spoof OpenCode's own client headers
  to reach free models — that is exactly the locked surface.
- Catalog: `GET https://opencode.ai/inference/v1/models` with the bearer
  key. Note this is **not** `{base}/models`, so the preset needs an explicit
  catalog URL/`catalogPath` override (the client already supports
  `catalogPath` in `OpenAiCompatibleClient.cs`). Filter the catalog to
  `type == "chat"` **and** paid models only (`cost.text.input.price > 0` or
  output price > 0; drop `*-free` ids and `big-pickle`), prefer
  `capabilities.tools.supported == true`, and show live prices. Keep manual
  model-ID entry for anything the filter hides.
- Default model: leave blank like other presets (catalog churns and promos
  expire); in help text suggest a cheap tool-capable paid model from the
  live list rather than hard-coding one.
- Access metadata: paid/account-dependent, notes must say "Paid credits
  required. OpenCode free models are not available outside OpenCode."
  Setup/docs links: `https://opencode.ai/console` (keys/billing) and
  `https://opencode.ai/docs/console/models`; add `opencode.ai` to the
  Settings setup-link host allowlist.
- Error mapping: `401` invalid/revoked key, `402` balance empty (tell the
  user to top up in Console; source https://opencode.ai/docs/console/billing),
  `403` free-model or key-scope refusal, `429` rate limit. Do not retry a
  `403` free-model error by changing headers/identity.
- Verification before release: real-key test with one cheap paid model
  (streaming + OMNIX tool call), catalog filter test proving no free model
  is offered, `402`/`401` message test, and confirmation that Test
  Connection fails with a bogus key despite the public catalog.

## Already possible today via Custom Provider (no code needed)

OMNIX's custom provider already supports OpenAI/Anthropic/Gemini-compatible
modes (`CustomOpenAiCompatibleAdapter.cs`, `ProviderProtocol.cs`), so a user
with Console credits can connect right now, entering the model ID manually
(custom catalog discovery will not hit the right `/models` path):

- OpenAI mode, base URL `https://opencode.ai/inference/openai/v1`,
  model e.g. `deepseek-v4.1-flash` or `claude-sonnet-5-5` (translation
  applies), key = Console API key.
- Anthropic mode, base URL `https://opencode.ai/inference/anthropic/v1`.
  Caution: OMNIX Anthropic mode sends `x-api-key`; Console documents bearer
  auth (https://opencode.ai/docs/console/api/inference), so OpenAI mode is
  the reliable path until tested otherwise.
- Gemini mode, base URL `https://opencode.ai/inference/google/v1beta`.
  Same auth-header caution (`x-goog-api-key` vs documented bearer).

So the preset's added value is discoverability, correct catalog filtering
(no free-model traps), session header, and `402` handling — not new model
access. That keeps the implementation small and honest.

## Sources

- https://opencode.ai/docs/console/models
- https://opencode.ai/docs/console/harnesses
- https://opencode.ai/docs/console/api/inference
- https://opencode.ai/docs/console/api/models
- https://opencode.ai/docs/console/api/ai-sdk
- https://opencode.ai/docs/console/go
- https://opencode.ai/docs/console/billing
- https://opencode.ai/docs/build
- https://opencode.ai/sdk
- https://opencode.ai/console
- https://opencode.ai/legal/terms-of-service
- https://registry.npmjs.org/%40opencode%2Fsdk
- https://www.turboai.dev/blog/opencode-zen-guide (rename timeline, secondary)
