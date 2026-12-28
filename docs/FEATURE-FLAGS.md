# Feature flags, kill switch, canary channel (lane C)

## Why
Professionals do not ship risky features to everyone at once. A flag lets a
bad feature be turned off in minutes — by the user locally, or remotely via
the update manifest — without an emergency release.

## Design
- Registry: `src/OMNIX.Core/Settings/FeatureFlags.cs`
  (`FeatureFlagRegistry`, `RemoteFlagManifest`).
- Gated riskiest features (default ON): `deterministic-build`,
  `dual-monitor-export`, `auto-update-install`.
- Precedence: local kill switch (`OmnixSettings.FeatureFlagOverrides`)
  > remote `disabled` list > canary rollout bucket > default ON.
- Remote manifest piggybacks on the existing update check (no extra
  request): `{"channel":"canary","rolloutPercent":10,"disabled":[...]}`.
- Fail-open: offline, missing, or malformed manifest never disables
  anything and never throws. Local overrides still apply offline.
- Canary rollout is a stable SHA-256 bucket of install id + flag key:
  same machine always gets the same answer; 10% ≈ 10% of installs.
- Channel setting: `OmnixSettings.UpdateChannelName` = `stable`|`canary`;
  UI strings `S.Flags.*` in Strings-en/fa.xml.

## Integration (wired in v0.2)
- `FeatureFlagGate` (same file) is the process-wide entry: settings are
  read live via a provider registered by `SettingsManager`; the remote
  manifest is set by `UpdateService.ParseLatestReleaseJson` when the
  release payload carries a `featureFlags` object. No provider, no
  manifest, or any error = enabled (default unchanged, fail-open).
- Wired points: deterministic build entry
  (`AiGateway.TryDeterministicTemplateBuildAsync` funnel, plus the
  spec-exhausted fallback in `ToolExecutor.ExecuteDatabaseAsync` —
  off = model path stands), dual-monitor export
  (`BugMonitor.BuildSendableReport` — off = dual section omitted and
  marked `feature_flag_disabled`, primary report still exports), and
  update install (`WorkspaceView.OnUpdateNow` — off = check/offer
  still work, nothing downloads or installs).
- Settings UI: three toggles + channel selector (`S.Flags.*`) in the
  General expander. Toggles show the local switch only (a remote
  disable is shown as a note, never persisted as a local OFF); only
  explicit OFF is stored. `ClampLimits` keeps only the three known
  keys and normalizes the channel to `stable`|`canary`.
- Canary bucket input is machine+user name, hashed, never stored or
  sent (there is no install-id setting yet).
- Deferred: publishing an actual remote manifest. The GitHub release
  payload has no `featureFlags` field today and release bodies stay
  empty, so the remote kill switch/canary rollout only activates once
  a manifest source is published; local kill switches work now.
  Release flow then: publish to canary at 10% -> watch dual-monitor
  reports -> raise to 100% / stable; remote `disabled` is the
  emergency brake.

## Tests
`FeatureFlagTests` (filter `flags`): defaults, offline fail-open,
local/remote kill precedence, canary 0/10/100%, clamping, bucket
determinism, wired-gate default/local/remote/fail-open, and settings
sanitizing.
