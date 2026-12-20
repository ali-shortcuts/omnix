# OMNIX installer size audit

Why the installer was ~40 MB, what changed, and what is still only an estimate
until Windows CI measures it.

## Audit findings

| Item | Finding |
| --- | --- |
| Dominant cost | Microsoft `vstor_redist.exe` (VSTO Runtime redistributable), ~39.7–39.9 MB. CI downloaded it from the official Microsoft URL (`download.microsoft.com/.../vstor_redist.exe`, the payload behind Microsoft download id 105890), signature-verified it, and `installer/installer.iss` embedded it with `Flags: dontcopy`. It was only *run* when the registry check `VstoRuntimeInstalled()` (`HKLM\SOFTWARE\Microsoft\VSTO Runtime Setup\v4R`/`v4`, version ≥ 10) failed — so most users downloaded ~40 MB for a prerequisite they already had. |
| Compression | Already `Compression=lzma2/max` + `SolidCompression=yes`. Nothing to gain there; the redistributable is itself a compressed package and barely shrinks further. |
| Payload staging | `build/package.ps1` already stages a flat, deduplicated payload from the three host handoffs with an extension allowlist (`.dll`/`.vsto`/`.manifest`/`.config`); PDBs never enter. Shared assemblies (e.g. `OMNIX.Core.dll`, `Newtonsoft.Json.dll`) ship once. |
| .NET Framework 4.8 | Not bundled. The installer only checks for it (`IsDotNetInstalled(net48, 0)`) and stops with a message if missing. |
| Installer languages | English only (`compiler:Default.isl`); new installer text follows that. |

## Decision: two variants from one script

`installer/installer.iss` now builds two variants via a preprocessor define:

| Variant | File | VSTO Runtime behaviour |
| --- | --- | --- |
| **Lite** (default) | `OMNIX-Setup-<ver>-Lite.exe` | Not bundled. If — and only if — the runtime check fails during `PrepareToInstall`, Setup asks for consent (non-silent installs) and downloads `vstor_redist.exe` (~39.9 MB) from the same official Microsoft URL CI uses, via Inno `DownloadTemporaryFile`. CI pins the expected SHA-256 with `/DVstoSha256=` (computed from CI's signature-verified copy); the downloaded file is additionally Authenticode-checked for a valid Microsoft signer via PowerShell before it is launched elevated (`runas`, as before). Declining, a download failure, a hash mismatch, or a signature failure aborts in `PrepareToInstall` — before any existing OMNIX installation is touched — with a message pointing to the Offline installer. Silent installs skip the consent prompt (the admin running `/SILENT` is the consent) but keep every verification and the same abort behaviour. |
| **Offline** (`/DOfflineBundle`) | `OMNIX-Setup-<ver>-Offline.exe` | Today's bundled behaviour, unchanged detection/registration. The redistributable entry gains `nocompression` (it is already compressed; recompressing gains ~nothing). Building Offline without `payload\vstor_redist.exe` is a compile-time `#error`, so a mislabelled "Offline" installer cannot be produced. |

Everything else — Office host detection, .NET 4.8 check, VSTO registry
detection, restart/recovery decision logic (`runtime-policy.iss`), canonical
per-user registration, maintenance task, verification — is identical in both
variants.

## Guards and gates added

- `build/package.ps1`
  - Fails if any `.pdb`/`.pfx`/`.snk`/`.key`/`.pem` or document file
    (`.md`/`.doc`/`.docx`/`.pdf`/`.rtf`/`.chm`/`.odt`) reaches the staged
    payload. (`README-first.txt` is intentional and stays.)
  - Fails if a same-named file from the three host handoffs has different
    SHA-256 hashes — flat-payload dedup must never silently keep one of two
    different copies.
  - Prints per-file sizes (already did) plus the payload total.
- `.github/workflows/build.yml`
  - Compiles **both** variants; fails if the Lite compile log references
    `vstor_redist.exe` (leak) or the Offline log does not (hollow).
  - Emits `build/artifact/size-report.json` (payload breakdown, Lite size,
    Offline size, redistributable size + SHA-256), prints it to the job
    summary, **fails if Lite > 10 MB** (10,485,760 bytes), warns if
    Offline > 48 MB (50,331,648 bytes).
  - Manifest lists both installers with sizes/hashes (`Installers` array);
    legacy `FileName`/`SizeBytes`/`Sha256` and `installer.sha256` describe
    Lite; `installers.sha256` carries both.
  - The Office-less preflight test runs the Lite installer (it must refuse at
    the host check, before any download); Defender scans both variants.
- `.github/workflows/development-preview-release.yml` publishes both
  installers (`OMNIX-AI-OFFICE-Setup-DEV-Lite.exe` / `-Offline.exe`), each with
  a `.sha256`, plus `size-report.json`, after verifying both hashes against
  the manifest, checksum file, and size report.

## Before / after (honest estimates)

Exact sizes are only provable in Windows CI (real payload + ISCC); the numbers
below are estimates until the first `size-report.json` lands.

| | Before | After (estimate) |
| --- | --- | --- |
| Default download | ~40 MB+ single installer | **Lite:** payload compressed + Inno overhead only — expected a few MB, hard-gated at ≤ 10 MB in CI |
| Offline download | (same file) | **Offline:** ≈ before (~40 MB+); `nocompression` on the redistributable may shift it slightly either way |
| Install-time download when VSTO is missing | 0 (bundled) | Lite: ~39.9 MB from Microsoft, only in that case, after consent |
| Install-time download when VSTO is present | 0 | 0 — and the initial download was ~30+ MB smaller |

## Afghanistan / offline tradeoff

Lite is the right default where bandwidth is expensive **and** the VSTO
Runtime is already present (common alongside a full Office install): the
download drops from ~40 MB to a few MB. But where connectivity is poor,
metered, or absent — and especially when sharing the installer person-to-person
(USB stick, local transfer, a shop PC with no Internet) — Lite can strand a
user whose machine lacks the runtime: it will ask, fail to download, and stop
(safely, preserving any existing install) with a pointer to Offline. So
**Offline is the shareable/archival variant** and should be the one copied
around offline; Lite is for direct downloads. Both are published side by side
so the choice is the user's, and the Lite failure message names the Offline
file explicitly.

## Deferred / rejected

- **`Strings.xaml` double-embed** (KB-scale): `OMNIX.Core.csproj` includes
  `Localization\Strings.xaml` as both `EmbeddedResource` and `Page`, so it is
  embedded twice. Real but tiny next to 39.9 MB; it is `src/`-owned and left
  for the UI/localization work.
- **Extracting sub-installers from `vstor_redist.exe`** to bundle only the
  needed pieces: rejected. It would break Microsoft's Authenticode signature,
  raise redistribution/licensing questions, and create an unsupported runtime
  install path — exactly the kind of fragility the prerequisite logic avoids.
- **Further payload slimming** (trimming assemblies, IL linking): not
  applicable to a .NET Framework VSTO payload without risking add-in load;
  revisit only if the Lite gate (10 MB) ever comes under pressure, using
  `size-report.json`'s per-file breakdown to target the real weight.
