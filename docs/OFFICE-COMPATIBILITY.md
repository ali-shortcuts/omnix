# OMNIX v0.2 — Office / Windows compatibility matrix

Supported floor: **Windows 10/11 (build ≥ 10240)** and **Office 2013 or
newer**, **32-bit and 64-bit** Office. Everything below is enforced in
code; real-Office behaviour is still **unproven** until tested on a real
Windows + Office machine (no Office exists in the build environment).

## Release matrix

Office 2016, 2019, 2021, 2024 and Microsoft 365 all report major version
**16.0**; their build ranges overlap over time (a serviced 2019 retail
build passes an early 2021 build), so build alone never proves the
family. `OfficeCompatibility.Classify` uses Click-to-Run
`ProductReleaseIds` as the authority and falls back to the Office 2016
floor when ids are missing (MSI 2016, or detection missed Click-to-Run).

| Release | Major | Evidence | OMNIX |
| --- | --- | --- | --- |
| Office 2007 | 12.0 | — | Refused: installer gate + runtime gate |
| Office 2010 | 14.0 | — | Refused: installer gate + runtime gate |
| Office 2013 | 15.0 | MSI `Office15`, `15.0` InstallRoot | Supported (floor) |
| Office 2016 | 16.0 | Year-less C2R ids (`ProPlusRetail`), MSI `Office16`, or 16.0 with no ids | Supported |
| Office 2019 | 16.0 | `…2019…` product ids | Supported |
| Office 2021 | 16.0 | `…2021…` product ids | Supported |
| Office 2024 | 16.0 | `…2024…` product ids | Supported |
| Microsoft 365 | 16.0 | `O365…` product ids | Supported |
| Future major | >16.0 | — | Allowed by gates; feature floor = newest known |

| Windows | Build | OMNIX |
| --- | --- | --- |
| Windows 8.1 and older | < 10240 | Installer refuses (English-only message) |
| Windows 10 | 10240–19045 | Supported |
| Windows 11 | ≥ 22000 | Supported |

Bitness: every OMNIX assembly is **AnyCPU** and runs in-process, so the
CLR matches the host bitness automatically; 32-bit Office on 64-bit
Windows and 64-bit Office are both supported. ARM64 Office is **not**
claimed. Registry detection (installer, maintenance script, and now
`EnvironmentDetector`) probes **both** registry views, because a 32-bit
Office process reads HKLM through WOW6432Node by default and can miss
the native Click-to-Run configuration.

## Gates (fail closed; installer English only, pane fa/en)

1. **Installer** (`CompatGateDecision`, mirrored in C#
   `CompatibilityGate`): Windows build < 10240, no Office, or only
   pre-2013 Office → Setup exits with an English-only message. A pre-2013
   Office beside a supported one only warns.
2. **Runtime** (`CompatibilityGate.RuntimeOfficeSupported`): the
   canonical `HKCU\Software\Microsoft\Office\<Host>\Addins\OMNIX`
   registration (`LoadBehavior` 3) is version-agnostic, so an older
   Office installed side-by-side *will* load OMNIX. Each host therefore
   checks `Application.Version` at startup and stays passive (no
   adapter, no panes, no COM writes) below 15.0 or when the version is
   unparsable; the ribbon button then shows the fa/en explanation.
3. **Formula gate** (`OfficeWriteSafety.ValidateExcelFormula` +
   `OfficeCompatibility.TooNewFunction`): catalog formulas only use
   Office-2013 functions. Model-written formulas are checked against the
   detected release and refused with a fallback hint instead of being
   written as `#NAME?`:
   - 2019+: `IFS`, `SWITCH`, `TEXTJOIN`, `CONCAT`, `MAXIFS`, `MINIFS`
     (not in perpetual 2016)
   - 2021+: `XLOOKUP`, `XMATCH`, `FILTER`, `SORT`, `SORTBY`, `UNIQUE`,
     `SEQUENCE`, `RANDARRAY`, `LET`
   - 2024+: `LAMBDA` family, `TEXTSPLIT`/`TEXTBEFORE`/`TEXTAFTER`,
     `VSTACK`/`HSTACK` and the array-reshaping set
   - Microsoft 365 only: `GROUPBY`, `PIVOTBY`, `REGEX*`, `TRIMRANGE`, …
   Fallbacks are named in the refusal (e.g. `XLOOKUP` → `INDEX+MATCH`,
   `TEXTJOIN` → `CONCATENATE` with `&`).

## PIA / interop

Projects compile against the Office 2013 (15.0) PIAs — the last PIA
version Microsoft shipped; 2016–365 expose the same COM interfaces.
`EmbedInteropTypes=True` (the Visual Studio default) embeds the used
type information into the OMNIX assemblies, so **no PIA needs to exist
in the target machine's GAC** and the payload leak gate
(`PAYLOAD_GAC_GUARD`) still forbids shipping PIA DLLs. Embedding also
lets a pre-2013 host load far enough for the runtime gate to explain
itself instead of failing to bind. COM surface used is therefore
2013-era by construction; the only late-bound calls are the documented
`ChartData` reflection pattern (Word/PowerPoint charts, 2013+).

## Proven / unproven

- **Proven locally** (`LaneCompatTests`): classification matrix,
  function gating + fallbacks, runtime-gate boundaries, Windows build
  boundaries, bitness rules, fa/en messages, and file contracts
  (embedded interop, both registry views, installer honesty).
- **Unproven**: loading in real Excel/Word/PowerPoint of every release
  and bitness, Inno Setup compilation of the edited installer text,
  VSTO manifest trust, ribbon/task-pane behaviour, and every COM call.
  These need the Windows CI build plus Ali's real Office machine.
