# OMNIX Provider Matrix

Last reviewed: **2026-12-19** (web research against provider docs/pricing pages and
dated independent trackers; every limit below is a snapshot, not a promise).

Policy: **free providers / free tiers first, not paid-only.** OMNIX loads model lists
dynamically where supported, surfaces free models first, and never silently falls
back from a free model to a paid one. A `429` stays a quota error; a `402` is
reported as empty credit.

Runtime policy (v0.1): provider health/circuit state is per provider+model
(free quotas are per model). A `402` and a long-`Retry-After` `429` open that
model's circuit immediately (capped 1 h) so the next send does not burn a
counted free-tier attempt; a short-refill `429` earns one retry. After a
failure OMNIX never switches provider/model and shows no switch dialog:
the selected model stays, the exact error is shown inline, and a clear
known-template database request still builds deterministically. Finish reasons are honored: `length`
output is never executed as a tool call or presented as complete,
content-filter/refusal stops get a clear message, and a clean plain-text
EOF without a terminal marker is accepted flagged `eof_unverified`
(tool calls stay strict). First run defaults to keyless Kilo
(`kilo-auto/free`), including healed blank settings.
Errors embedded in an HTTP-200 body or a mid-stream error chunk
(`{"error":{"code":429}}`, Anthropic `overloaded_error`, Gemini
`RESOURCE_EXHAUSTED`) keep their 402/429/503 category, circuit and
retry decision instead of collapsing into a generic empty response;
a `Retry-After` sent only inside the error body is honored the same
way (header wins). Loopback/private-LAN endpoints bypass the system
proxy (a proxy cannot reach the LAN box and must not see clear-text
LAN keys); public cloud endpoints keep the system proxy.

## What changed in this review (Dec 2026)

- **Mistral free API is gone** (Nov 2026): Free mode excludes API access; free-mode
  keys return HTTP 402 until prepaid credits are enabled. Preset kept, relabeled paid.
- **Hugging Face free inference credits are gone** (16 Nov 2026): free accounts get
  no monthly credits and must buy credits first. Preset kept, relabeled paid.
- **Cerebras has no permanent free tier**: one-time $5 trial credit (30 days) only
  after adding a verified payment method. Relabeled card-gated trial.
- **Groq free plan was cut** (Dec 2026): chat models now 10 req/min, 100 req/day,
  200k tokens/day each; Llama models left the free plan. Default is `openai/gpt-oss-120b`.
- **GitHub Models was retired** 30 Jul 2026 — not added.
- **Gemini is not offered in Afghanistan** (Google region list) and NVIDIA account
  phone verification excludes Afghan numbers — neither leads the provider list.
- **Added:** Kilo Gateway (keyless free models), Z.ai GLM (free Flash models),
  Cohere (free trial key), Qwen/Alibaba Model Studio (90-day free quota, Singapore).

## Presets in OMNIX (recommended order)

| Provider | ID | Base URL | Key / card | Free offer (2026-12-19) | Default model | Key signup |
|---|---|---|---|---|---|---|
| Kilo Gateway | `kilo` | `https://ai-gateway.kilo.ai/api/v1` | **No key needed** / no card | Free `:free` models + `kilo-auto/free`, ~200 req/hour per IP. Router may route to providers that log prompts — not for confidential documents | `kilo-auto/free` | https://kilo.ai/gateway (optional) |
| Z.ai (GLM) | `zai` | `https://api.z.ai/api/paas/v4` | Key / no card | `glm-4.7-flash`, `glm-4.5-flash`, `glm-4.6v-flash` (vision) listed $0; concurrency limits unpublished | `glm-4.7-flash` | https://z.ai/manage-apikey/apikey-list |
| Groq | `groq` | `https://api.groq.com/openai/v1` | Key / no card | Free plan: 10 RPM, 100 RPD, 8k TPM, 200k TPD per chat model (`gpt-oss-120b/20b`, `qwen/qwen3.8-27b`) | `openai/gpt-oss-120b` | https://console.groq.com/keys |
| OpenRouter | `openrouter` | `https://openrouter.ai/api/v1` | Key / no card | `:free` models: 20 RPM, 50 RPD (1,000 RPD after buying $10 credits once). Failed attempts count | `openrouter/free` | https://openrouter.ai/settings/keys |
| Cloudflare Workers AI | `cloudflare` | `https://api.cloudflare.com/client/v4/accounts/{account_id}/ai/v1` | Token + account ID / no card | 10,000 Neurons/day free, resets 00:00 UTC; past cap requests fail (no surprise billing on Free plan). Some models Paid-only | `@cf/openai/gpt-oss-120b` | https://dash.cloudflare.com/ |
| Cohere | `cohere` | `https://api.cohere.ai/compatibility/v1` | Trial key / no card | 1,000 calls/month, 20 chat RPM; trial = evaluation only, not production/commercial | `command-a-plus-05-2026` | https://dashboard.cohere.com/api-keys |
| Qwen (Alibaba) | `qwen` | `https://dashscope-intl.aliyuncs.com/compatible-mode/v1` | Key / no card to start | Free quota typically 1M tokens per eligible model, 90 days, **Singapore region only**; then auto-bills unless *Free Quota Only* is enabled per model | `qwen3.8-flash` | https://modelstudio.console.alibabacloud.com/ |
| SambaNova | `sambanova` | `https://api.sambanova.ai/v1` | Key / no card | Free while no payment method linked: 20 RPM, 20 RPD, 200k TPD per model; all models Preview | `gpt-oss-120b` | https://cloud.sambanova.ai/ |
| Google Gemini | `gemini` | native Gemini API | Key / no card | Flash ~5 RPM / 20 RPD; Flash-Lite ~15 RPM / 500 RPD; Gemma 4 30 RPM / 14,400 RPD. Free-tier content may train Google models. **Not available in Afghanistan** | `gemini-3.8-flash` | https://aistudio.google.com/apikey |
| NVIDIA NIM | `nvidia` | `https://integrate.api.nvidia.com/v1` | Key / no card | Free prototyping endpoints ~40 RPM, no per-token billing; evaluation only, prompts may be recorded. Phone verification excludes Afghanistan + 13 others | `nvidia/nemotron-3.5-lightning-30b-a3b` | https://build.nvidia.com/ |
| SiliconFlow | `siliconflow` | `https://api.siliconflow.com/v1` | Key / no card | Selected free models with fixed limits + small signup credit; most catalog paid; unverified accounts report 402s on some free models | `deepseek-ai/DeepSeek-V4-Flash` | https://cloud.siliconflow.com/ |
| Cerebras | `cerebras` | `https://api.cerebras.ai/v1` | Key / **card required** | One-time $5 trial, 30 days, after verified payment method; trial `gpt-oss-120b` 5 RPM, 1M tokens/day | `gpt-oss-120b` | https://cloud.cerebras.ai/ |
| Mistral | `mistral` | `https://api.mistral.ai/v1` | Key / **paid API** | No free API since Nov 2026 (402 on Free mode); cheap pay-as-you-go | `mistral-small-latest` | https://console.mistral.ai/ |
| Hugging Face | `huggingface` | `https://router.huggingface.co/v1` | Token / **credits required** | No free monthly credits since Nov 2026; PRO includes $2/month | `openai/gpt-oss-120b:fastest` | https://huggingface.co/settings/tokens |
| Custom / Agent Router | `custom` / `agentrouter` | user endpoint | Optional | OpenAI-, Anthropic- or Gemini-compatible; loopback = local | user configured | — |
| Ollama / LM Studio | `ollama` / `lmstudio` | localhost | No | Local, no cloud billing | first local model | — |

Preset definitions for the OpenAI-compatible rows live in
`src/OMNIX.Core/AiGateway/ProviderPresets.cs` (pure, unit-tested); dedicated
adapters keep their metadata in `ProviderRegistry`.

## Evaluated and not added (2026-12-19)

| Provider | Finding | Decision |
|---|---|---|
| GitHub Models | Fully retired 30 Jul 2026 | Reject — dead |
| DeepSeek API | No free tier; prepaid balance, 402 at zero (cheap: flash $0.15/$0.60 per 1M off-peak) | No preset; Custom covers it |
| Moonshot Kimi | No free tier; $1 minimum recharge, $5 voucher after $5 | No preset; Custom covers it |
| Together AI | No free trial; $15 minimum first purchase | Reject — paid-only |
| Fireworks AI | $1 one-time starter credit, then prepaid | Reject — token trial |
| Pollinations | Keyless but 1 req/45s, 100/day/IP, 16k-char prompts, 1.5k-token replies, legacy/best-effort | Reject — unusable for multi-step Office agent work |
| OVHcloud AI Endpoints | Anonymous 2 RPM/IP/model, no key; key needs payment method | Reject for now — too slow for agent loops; revisit as emergency fallback |
| Scaleway Generative APIs | 1M free tokens one-time, then auto-billing; account/card requirements unclear | Reject — one-time + auto-bill risk; Custom covers it |
| AgentRouter | Existing custom-mode preset, user-configured endpoint | Keep as-is |
| OpenCode Console (formerly Zen) | Paid pay-as-you-go only from third-party harnesses; free-tier models locked to OpenCode's own client (403 elsewhere) | No preset yet; Custom Provider covers it. See docs/OPENCODE-FEASIBILITY.md |

## Afghanistan / geo notes (honest limits)

- **Gemini API/AI Studio: Afghanistan is not on Google's available-regions list.**
  Requests from an Afghan IP fail; OMNIX does not help circumvent region terms.
- **NVIDIA:** free-endpoint key signup requires phone verification that excludes
  Afghanistan (and Bangladesh, Pakistan, Iran, Russia, etc. per build.nvidia.com).
- **Card-gated trials (Cerebras, Mistral paid, HF credits)** are effectively
  unavailable to most Afghan users without an international payment method.
- Groq/OpenRouter/Cloudflare/Z.ai/Cohere/SambaNova/Qwen/Kilo publish no
  Afghanistan exclusion that we could find, but signup success from Afghanistan
  (phone/email verification, IP reputation) is **not verified on a real Afghan
  connection** — treat as unproven until tested there. US/EU sanctions target
  listed persons/entities, not Afghan civilians generally, but providers apply
  their own compliance filters and can 403 without explanation.
- Local Ollama/LM Studio remain the only zero-geo-risk option.

## Rate-limit behavior

- `429` with a provider `Retry-After` of **≤30s** is retried (bounded, max 2
  retries) — this covers per-minute refills such as Groq TPM.
- `429` without `Retry-After`, or with a long one (daily quota), **fails fast**:
  retrying would burn counted free attempts (OpenRouter counts failures) and
  stall Office. The user sees the short fa/en rate-limit message.
- `402` maps to `payment_required` with a fa/en "credit empty" message
  (`Err.PaymentRequired`, wired through `HttpStatusMapper`; 429 likewise via
  `Err.RateLimit`) — the
  expected failure for Mistral Free mode, HF without credits, empty DeepSeek-style
  balances, etc.
- Provider response bodies are never copied into errors/logs; only the numeric
  `retry_after_seconds` is retained.

## Secrets and privacy

- API keys are stored with Windows DPAPI (`CurrentUser`) and are not logged.
- Cloud sends are subject to OMNIX Privacy Mode before the provider call.
- Kilo's free router and Gemini's free tier may log/train on prompts; their
  access notes say so in Settings. Do not send confidential documents there.
- Official setup links are HTTPS and restricted to a hard-coded provider-owned
  host allowlist in Settings (`AllowedOfficialHosts`, incl. `kilo.ai`, `z.ai`,
  `docs.z.ai`, `dashboard.cohere.com`, `docs.cohere.com`,
  `modelstudio.console.alibabacloud.com`, `www.alibabacloud.com`).
- A local Custom endpoint is treated as local only because the URL is loopback;
  OMNIX cannot guarantee that third-party local server software will not itself
  forward data elsewhere.

## Runtime release gate

Provider code compiling is not enough for release. Before release, test at least:

1. API-key save/reload without plaintext leakage (including keyless Kilo with no key).
2. Detect models against each configured cloud provider; free models listed first,
   discovered models in the Settings model list (not flooded into the combo).
3. Text streaming round-trip for Kilo, Z.ai, Groq, OpenRouter, Cloudflare, Cohere,
   Qwen, SambaNova (and Gemini/NVIDIA where region allows).
4. Correct `401/403`, `402`, `429` (short vs daily), timeout and provider-policy
   error classification; 429 short Retry-After retries once and succeeds.
5. Vision request only on a model whose live catalog actually supports it.
6. Local-only request with the Internet disconnected and a local model running.
7. OpenRouter `openrouter/free` and Kilo `kilo-auto/free` with no credits/key.
8. Qwen free-quota model in Singapore region; verify no paid fallback is claimed free.
9. Custom provider once without an API key and once with one.
10. Every Settings `Get API Key` button opens only the intended provider host
    (there is no separate provider documentation button in shipped Settings).
11. Signup + first call from a real Afghanistan connection for Kilo, Z.ai, Groq,
    OpenRouter, Cloudflare, Cohere (geo claim verification).

Do not mark an unexecuted provider test PASS.

## Sources (checked 2026-12-19)

Official pages are in the table above. Dated corroboration used for limits/geo:
Groq free-plan cut and model list (console.groq.com/docs/rate-limits via
luciqa.com/blog/groq-free-tier-rate-limits, verified 2026-12-15); OpenRouter free
limits (deftrouter.com/blog/openrouter-free-models, 2026-12-15); Mistral free API
removal (luciqa.com/blog/how-to-get-a-free-mistral-api-key, verified 2026-12-11);
Hugging Face credit removal (enrai.web.id/blog/huggingface-inference-api-2026,
16 Nov 2026 change); Cerebras trial (luciqa.com/blog/is-cerebras-api-still-free,
2026-12-11); SambaNova free tier (docs.sambanova.ai rate limits via
freellmapihub.com/p/sambanova, 2026-12-01); NVIDIA free endpoints + phone-country
exclusions (byoklist.com/guides/nvidia-api-key, 2026-11-24;
github.com/mvalentsev/awesome-free-ai-coding nvidia-nim, 2026-09-25); Cloudflare
Neurons (developers.cloudflare.com/workers-ai/platform/pricing via
freellm.today/provider/cloudflare-workers-ai, 2026-12-14); Cohere trial
(docs.cohere.com/docs/rate-limits, updated 2026-12-07); Z.ai free Flash
(docs.z.ai pricing via aicost.tools/llm-cost/zhipu, 2026-12-11); Qwen free quota
(alibabacloud.com/help/en/model-studio/get-api-key; quota terms via
github.com/mvalentsev/awesome-free-ai-coding alibaba-model-studio, 2026-12-17);
Kilo keyless free pool (kilo.ai/docs/gateway via free-llm.com/guides/openrouter-alternatives,
2026-12-19); Gemini regions/Afghanistan (ai.google.dev available-regions via
mvalentsev.github.io/awesome-free-ai-coding/providers/google-ai-studio, 2026-12-17);
GitHub Models retirement (klymentiev.com/blog/github-models-shutdown, 30 Jul 2026);
DeepSeek/Moonshot/Together/Fireworks paid-only findings (provider pricing pages via
aiforgeguide.com, broadrouter.com, checked Nov–Dec 2026); Pollinations limits
(raw.githubusercontent.com/pollinations/pollinations/master/APIDOCS.md);
OVH/Scaleway (help.ovhcloud.com AI Endpoints capabilities; scaleway.com pricing,
checked Nov–Dec 2026); SiliconFlow free models/limits
(docs.siliconflow.com rate limits; freellm.site/providers/siliconflow, Sep 2026).
