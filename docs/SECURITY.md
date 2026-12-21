# OMNIX security policy (area F hardening)

Code: `src/OMNIX.Core/Security/SecurityPolicy.cs` (pure, unit-tested),
wired into the custom-provider adapter, picture insertion, About-page
exports, settings load, log redaction and knowledge-pack verification.

## API keys

- Stored only as DPAPI blobs (`ProtectedData`, `DataProtectionScope.CurrentUser`,
  app entropy) under `protectedKeys` in `%LOCALAPPDATA%\OMNIX\settings.dat`.
  Never in the settings POCO, never logged (`LogRedactor` runs on every log
  line), never in the diagnostic export (allowlist-only `DiagnosticReport`)
  or recipe export (structure-only by construction).
- Legacy/hand-edited plaintext key fields (`apiKeys`, `apiKey` inside a
  custom-endpoint config, …) are migrated into the DPAPI store on load and
  the file is immediately re-saved without them (`LegacyKeyMigration`).
- A corrupt settings file is **not** copied to a `.corrupt-*` backup: it may
  contain legacy plaintext keys. Cross-process (Excel/Word/PowerPoint share
  one file): a watcher reloads other hosts' changes live, saves merge
  three-way under a named mutex so a stale host cannot revert another
  host's privacy/mode/provider/key changes, a corrupt external file never
  replaces the last good in-memory state and is overwritten only by an
  explicit Settings-page save, and keys that fail DPAPI unprotect are
  preserved as ciphertext instead of being deleted by the next save.
- In memory, keys exist as strings in `ProviderCredentials` for the request;
  capability-evidence cache keys are SHA-256 hashes, never persisted/logged.

## Custom-provider endpoints (SSRF decision)

The endpoint is typed by the user in Settings, so it is explicit user
intent — but not every address is a legitimate AI server:

| Target | HTTP | HTTPS | Privacy class |
|---|---|---|---|
| Loopback (`localhost`, `127/8`, `::1`) | allowed | allowed | Local |
| Private LAN (RFC1918, CGNAT/Tailscale `100.64/10`, ULA, `*.local`, intranet name) | allowed | allowed | Cloud (data leaves this PC) |
| Public host | **refused** | allowed | Cloud |
| Cloud metadata / link-local (`169.254/16`, `metadata.google.internal`, `metadata.goog`, `fd00:ec2::254`, `fe80::/10`, `100.100.100.200`, `0/8`) | **blocked** | **blocked** | — |

- Metadata blocking covers integer/hex/octal IPv4 spellings
  (`2852039166`, `0xa9fea9fe`, `0251.0376.0251.0376`), IPv4-mapped IPv6, and
  IPv4 embedded in IPv6 transition forms (NAT64 well-known/local-use, 6to4,
  Teredo incl. its obfuscated client address, IPv4-compatible/translated);
  multicast targets are blocked too. A transition form embedding a private
  address classifies as Private LAN, never Loopback — traffic still leaves
  via a translator/relay, so Local privacy rules must not apply.
- Only `http`/`https`; no embedded userinfo, query or fragment (credential
  smuggling); URL length capped.
- Redirects are disabled globally (`HttpClientFactory.AllowAutoRedirect =
  false`), so an allowed endpoint cannot bounce OMNIX — with its
  `Authorization` header and Office context — to a blocked/internal one.
- Proxy: loopback/private-LAN endpoints bypass the system proxy
  (`HttpClientFactory.ShouldBypassProxy`); public cloud endpoints keep
  it. IPv6 zone ids (`[fe80::1%25eth0]`), reserved/broadcast IPv4
  (`240/4`, `255.255.255.255`, `192.0.0.0/24`) are blocked, and
  site-local `fec0::/10` classifies as Private LAN.
- Known limit: a public hostname that DNS-resolves to a private/metadata
  address is not pre-resolved/blocked (racy, TOCTOU, breaks offline LAN
  names). The user typed that hostname; the response is untrusted model
  output, never instructions or code (`UntrustedData`, tool whitelist).
  Exception: wildcard-DNS names embedding the target in the hostname
  (`169.254.169.254.nip.io`, `169-254-169-254.sslip.io`) are blocked when
  the embedded quad is metadata/link-local; embedded private/loopback
  quads stay Public class (HTTPS + cloud privacy), never Local.
- Extra provider headers can never set proxy/framing headers
  (`Proxy-Authorization`, `Forwarded`, `X-Forwarded-*`, `Expect`, `TE`,
  `Upgrade`, `Accept-Encoding`, …) on top of the auth/host/framing
  blocklist (`ProviderProtocol.IsValidExtraHeaderName`).
- Legacy plaintext-key migration also sweeps nested/foreign shapes
  (`{"providers":[{"id":"groq","apiKey":…}]}`) with a bounded recursive
  scan; `protectedKeys` (the DPAPI store) is never swept, and structural
  containers are never mistaken for provider ids.

## Paths

- Model-supplied picture paths: absolute local drive paths only. UNC,
  device (`\\.\`), extended-length (`\\?\`), ADS (`file.png:stream`),
  `.`/`..` segments, reserved device names (`NUL`, `CON`, …), trailing
  dot/space segments, wildcards/control chars and URLs are refused;
  image-extension allowlist + 20 MB cap stay in `OfficeCapabilityMedia`.
- User-picked export paths (SaveFileDialog = explicit intent): UNC shares
  allowed; device/extended prefixes, ADS, traversal segments, reserved
  names and wrong extension refused (`PathPolicy.ValidateUserPickedExportPath`,
  wired into diagnostics + recipe export).
- `PathPolicy.IsWithinDirectory` is the join-under-root check for restricted
  directories (normalizes `.`/`..` before comparing).

## Knowledge pack integrity

- Single JSON document; OMNIX has no archive extraction anywhere, so there
  is no zip-slip surface.
- Caps on untrusted pack input: ≤2M chars (fetch/on-disk byte cap is 3×
  that for UTF-8), ≤2000 recipes, ≤500 template defaults, default key
  ≤128 / value ≤512 chars, JSON depth ≤32, version components ≤9999,
  duplicate recipe hashes rejected, checksum must be SHA-256 hex and is
  compared in constant time; version never downgrades (a release pack
  replaces its own prerelease). `generatedUtc` must be a valid UTC stamp
  and template-default keys lowercase, or the pack is rejected.
- Recipe counts clamp instead of overflowing/throwing on hostile values.
- Fetch: HTTPS only, metadata/credentialed URLs refused before fetching,
  redirects refused, body streamed with a hard size cap; on-disk pack is
  size-checked before reading. Any failure keeps the current/bundled pack.
  Fetching and recipe sharing happen only from explicit About clicks:
  sharing opens the prefilled `recipe.yml` issue form for the user to
  review, confirm and submit themselves (docs/LEARNING.md).

## Lane 14 security-deep pass (v0.1, local)

- Edit-mode confirmation classifies the **decoded** capability id, so
  JSON escapes (`worksheet\u002edelete`) cannot hide a destructive call;
  refresh/recalculate capabilities that re-evaluate external links,
  fields, connections or web functions also confirm, with a preview
  warning. Preview arguments redact nested secret-named properties.
- Find/replace cannot smuggle Word `^` codes (clipboard `^c`, match
  `^&`, …), Excel formula/DDE/external-workbook replacements, or
  function-name rewrites (`SUM`→`WEBSERVICE`); Excel header/footer text
  refuses path/file/page/picture `&` codes. Hyperlinks to metadata/
  link-local hosts, Word fields with nested braces, and cloud/legacy
  Excel functions (`PY`, `TRANSLATE`, `FIELDVALUE`, XLM `EVALUATE`/`EXEC`,
  …) are refused.
- Cross-app handoff and change journal refuse plaintext payloads on
  Windows (no DPAPI downgrade), handoff expiry is compared in true UTC
  with future-dated packets refused and one-shot consume claimed by
  atomic file move; journal entries are bound to their originating
  document (hash only) and Excel reverts pre-validate the whole snapshot.
- Settings merge resolves privacy/safety fields most-restrictively
  (vision override, prefer-local, confirm-every-write, context/history
  caps), including enum-name forms. Export redaction strips emails,
  bare drive paths and bare IPs; compound secret names and PEM private
  keys are redacted in logs.
- Prompt-injection fencing neutralizes forged BEGIN/END UNTRUSTED lines,
  detects tool-steering document text, single-lines document names in
  the system prompt, and the confirm dialog strips bidi override
  controls (ZWNJ preserved). Knowledge-pack updates require public
  HTTPS and reject future-dated packs.
