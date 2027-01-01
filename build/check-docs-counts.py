#!/usr/bin/env python3
"""Docs count gate: every current-count claim in the docs must agree
with reality, in both languages.

Why this exists: the test total is written in several places, once in
Persian digits (docs/RELEASE-NOTES.md fa section). A commit that
updated the Latin-digit mentions by search-and-replace missed the
Persian-digit one, so fa said 8,710 while en said 8,714. The in-suite
DocsVersionTests caught fa!=en, but nothing checked the docs against
the *actual* suite total, the actual localization-key count, or the
actual capability registry -- all docs could be consistently stale
and every gate would pass.

This gate derives the actuals and scans ALL Markdown for count
claims (Latin and Persian digits):

- localization keys: counted from Strings-en.xml / Strings-fa.xml
  (which must also agree with each other);
- capabilities: counted from the registry sources exactly as
  LaneCoverageTests does (engine/extensions/media descriptors plus
  the host-implicit Excel/Word/PowerPoint catalogs), per host, plus
  the high-risk/confirm-in-Edit subset from Tools.cs;
- corpus records: counted from knowledge/corpus/excel-training-corpus.part*.jsonl;
- trainer exercises / exercise modes: not statically derivable, so
  every claim must be one single value across all docs (a stale
  second copy fails instead of blending in);
- test total: with --test-log, parsed from the suite's own
  "== N passed, 0 failed ==" line; without it, all current mentions
  must still be one single value across fa+en (preflight mode).

Historical point-in-time counts (dated audits, earlier traceability
rounds, the coverage doc's before/after chain) are allowlisted per
file+value+occurrences, and the allowlist itself is checked for
staleness, so a new stale mention -- or a second copy of a historical
one -- fails instead of blending in. Required current surfaces are
pinned too, so deleting a claim fails rather than passing silently.
"""
import argparse
import collections
import pathlib
import re
import sys
import xml.etree.ElementTree as ET

ROOT = pathlib.Path(__file__).resolve().parent.parent
errors = []


def read(relative):
    return (ROOT / relative).read_text(encoding="utf-8")


# --- Actuals -------------------------------------------------------------

def actual_keys():
    counts = {}
    for lang in ("en", "fa"):
        tree = ET.parse(ROOT / f"src/OMNIX.Core/Localization/Strings-{lang}.xml")
        counts[lang] = sum(1 for el in tree.getroot()
                           if el.tag.endswith("}String"))
    if counts["en"] != counts["fa"]:
        errors.append(f"localization dictionaries disagree: {counts}")
    return counts["en"]


def actual_corpus():
    parts = sorted((ROOT / "knowledge/corpus").glob(
        "excel-training-corpus.part*.jsonl"))
    return sum(1 for part in parts
               for line in part.read_text(encoding="utf-8").splitlines()
               if line.strip())


def actual_capabilities():
    caps = []  # (host, id)
    rx = re.compile(
        r'(?:C|Add)\(\s*(?:x,\s*)?HostType\.(\w+)\s*,\s*"([^"]+)"\s*,'
        r'\s*"[^"]*"\s*,\s*"(?:[^"\\]|\\.)*"\s*,\s*"(?:[^"\\]|\\.)*"')
    for name in ("OfficeCapabilityEngine", "OfficeCapabilityExtensions",
                 "OfficeCapabilityMedia"):
        caps += [(m.group(1), m.group(2))
                 for m in rx.finditer(read(f"src/OMNIX.Core/Context/{name}.cs"))]
    implicit = [
        ("ExcelCapabilityPlan", "Excel", r'\bE\("([^"]+)",\s*"[^"]*"'),
        ("OfficeCapabilityWordLane", "Word", r'Add\(x,\s*"([^"]+)",\s*"[^"]*"'),
        ("OfficeCapabilityPowerPoint", "PowerPoint",
         r'Add\(x,\s*"([^"]+)",\s*"[^"]*"'),
    ]
    for name, host, pattern in implicit:
        caps += [(host, m.group(1)) for m in
                 re.finditer(pattern, read(f"src/OMNIX.Core/Context/{name}.cs"))]
    if len(set(caps)) != len(caps):
        errors.append("capability registry has duplicate (host,id) descriptors")
    per_host = collections.Counter(host for host, _ in caps)

    tools = read("src/OMNIX.Core/Tools/Tools.cs")
    segment = tools[tools.index("HighRiskCapabilities ="):
                    tools.index("public static bool IsHighRisk")]
    high_risk_ids = set(re.findall(r'"([a-z][a-z0-9_.]+)"', segment))

    def is_high_risk(cap_id):  # mirrors AgentModePolicy.IsHighRisk
        return (cap_id in high_risk_ids or "delete" in cap_id
                or "protect" in cap_id)

    hr_per_host = collections.Counter(
        host for host, cap_id in caps if is_high_risk(cap_id))
    return {
        "total": len(caps),
        "per_host": (per_host["Excel"], per_host["Word"],
                     per_host["PowerPoint"]),
        "high_risk": sum(hr_per_host.values()),
        "hr_per_host": (hr_per_host["Excel"], hr_per_host["Word"],
                        hr_per_host["PowerPoint"]),
    }


# --- Claim scanning ------------------------------------------------------

FA_DIGITS = "۰۱۲۳۴۵۶۷۸۹"
AR_DIGITS = "٠١٢٣٤٥٦٧٨٩"


def norm_number(text):
    for i, ch in enumerate(FA_DIGITS):
        text = text.replace(ch, str(i))
    for i, ch in enumerate(AR_DIGITS):
        text = text.replace(ch, str(i))
    return int(text.replace(",", "").replace("٬", ""))


# A suite-total claim is a grouped thousands number (8,714 / ۸٬۷۱۴);
# subset counts like "48 tests" are not suite totals and are ignored.
# Ungrouped 5+-digit totals (38690 tests) are suite totals too:
# requiring grouping let that spelling sail past the scanner.
GROUPED = (r"(?:[0-9]{1,3}(?:,[0-9]{3})+|[0-9]{5,}"
           r"|[۰-۹]{1,3}(?:٬[۰-۹]{3})+|[۰-۹]{5,})")
NUM = r"([0-9][0-9,]*)"

PATTERNS = {
    "tests": [
        rf"(?<![0-9,])({GROUPED})[ \t]+(?:tests|تست)\b",
        # **36,195** tests / 36,195 automated tests / line-wrapped
        # claims escaped the plain form.
        rf"\*\*({GROUPED})\*\*[ \t]+(?:tests|تست)\b",
        rf"(?<![0-9,])({GROUPED})[ \t]+automated[ \t]+tests\b",
        rf"(?<![0-9,])({GROUPED})\s+(?:tests|تست)\b",
        rf"(?i:automated tests) \(({GROUPED})\)",
        rf"\*\*({GROUPED}) passed\b",
        # Table-row form (playbook snapshot): bare number, no
        # "tests" word after it -- was a blind spot.
        rf"Automated tests \| \*?\*?({GROUPED})\b",
    ],
    "caps": [
        rf"(?<![0-9,]){NUM}[ \t]+(?:Office[ \t]+)?"
        r"(?:capabilities|implemented operations|registry descriptors)\b",
        rf"\*\*{NUM}\*\*[ \t]+capabilities\b",
        rf"\*\*{NUM}\*\* \([0-9]+ Excel, [0-9]+ Word, [0-9]+ PowerPoint\)",
        rf"registry counts \({NUM} = [0-9]+/[0-9]+/[0-9]+\)",
        rf"of {NUM} host entries\b",
        # Label-then-number table rows (README/playbook) and the
        # parenthesised traceability form were blind spots.
        rf"(?:Office capabilities|Capabilities) \| \*?\*?{NUM}\b",
        rf"Capability registry unchanged \({NUM}\)",
        # Persian-digit caps claim (release notes fa section):
        # the gate was built for fa/en drift but only checked
        # fa test totals, never fa capability counts.
        r"([0-9\u06F0-\u06F9][0-9,\u06F0-\u06F9\u066C]*) قابلیت Office",
    ],
    "host_split": [
        r"Excel ([0-9]+)[ \t]*/[ \t]*Word ([0-9]+)[ \t]*/[ \t]*"
        r"(?:PowerPoint|PPT) ([0-9]+)",
        r"\(([0-9]+) Excel, ([0-9]+) Word, ([0-9]+) PowerPoint\)",
        r"\(Excel ([0-9]+), Word ([0-9]+),\s+PowerPoint ([0-9]+)\)",
        r"\*\*([0-9]+) Excel\*\*, \*\*([0-9]+) Word\*\*, and "
        r"\*\*([0-9]+) PowerPoint\*\*",
        r"Excel: ([0-9]+), Word: ([0-9]+), PowerPoint: ([0-9]+)",
        r"registry counts \([0-9]+ = ([0-9]+)/([0-9]+)/([0-9]+)\)",
        rf"capabilities \({NUM}/{NUM}/{NUM}\)",
        r"Excel \u200f?([0-9\u06F0-\u06F9]+)\u060c Word \u200f?([0-9\u06F0-\u06F9]+)\u060c PowerPoint \u200f?([0-9\u06F0-\u06F9]+)",
    ],
    "corpus": [
        rf"(?<![0-9,])({GROUPED})-record corpus\b",
        rf"(?<![0-9,])({GROUPED})[ \t]+records\b",
        rf"\*\*({GROUPED}) records\*\*",
    ],
    "exercises": [
        rf"(?<![0-9,])({GROUPED})\s+(?:deterministic\s+)?exercises\b",
        rf"\(({GROUPED}) exercises\)",
    ],
    "exercise_modes": [
        r"([0-9]+)[ \t]+(?:trainer[ \t]+)?exercise modes\b",
        r"exercises in ([0-9]+) modes\b",
    ],
    "keys": [
        rf"(?<![0-9,+≤]){NUM}[ \t]+"
        r"(?:localization keys|fa/en keys|keys fa\+en|fa\+en keys)\b",
        rf"\(({NUM[1:-1]}) keys\)",
        rf"localization \*\*{NUM} keys\b",
        rf"Localization keys\s+{NUM} fa\+en\b",
        rf"(?<![0-9,+≤]){NUM}[ \t]+keys\b",
    ],
}

# Historical point-in-time claims: (file, class, value) -> occurrences.
# Dated audits and earlier rounds keep their then-true numbers; anything
# not listed here must be the current value.
HISTORICAL = {
    # test totals at the time of each dated audit / traceability round
    ("docs/ISSUES-TRIAGE-2026-12-20.md", "tests", 3771): 1,
    ("docs/OLD-VS-NEW-AUDIT-2026-12-20.md", "tests", 3824): 2,
    ("docs/AFGHAN-EXAMPLES.md", "tests", 1530): 1,
    ("docs/AGENT-WIRING.md", "tests", 2313): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "tests", 3272): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "tests", 4803): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "tests", 5502): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "tests", 7082): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "tests", 7094): 1,
    # capability counts: competitor baseline, coverage before/after chain
    ("docs/COMPETITOR-RESEARCH.md", "caps", 216): 1,
    ("docs/CAPABILITY-COVERAGE.md", "caps", 202): 1,
    ("docs/OLD-VS-NEW-AUDIT-2026-12-20.md", "caps", 202): 1,
    ("docs/CAPABILITY-COVERAGE.md", "caps", 216): 1,
    ("docs/CAPABILITY-COVERAGE.md", "host_split", (86, 65, 51)): 1,
    ("docs/CAPABILITY-COVERAGE.md", "host_split", (92, 69, 55)): 1,
    ("docs/OLD-VS-NEW-AUDIT-2026-12-20.md", "host_split", (92, 69, 55)): 1,
    # localization keys in earlier rounds / dated audit
    ("docs/OLD-VS-NEW-AUDIT-2026-12-20.md", "keys", 234): 2,
    ("docs/OLD-VS-NEW-AUDIT-2026-12-20.md", "keys", 98): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "keys", 228): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "keys", 311): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "keys", 328): 3,
    # training-mode measurements are a labelled snapshot on the
    # earlier corpus; current-corpus claims must use the actual
    ("docs/TRAINING-MODES.md", "corpus", 4072): 2,
}

# Current claims that must exist (file, class) -> minimum occurrences,
# so deleting a claim fails instead of passing silently.
REQUIRED = {
    ("README.md", "tests"): 2,
    ("README.md", "caps"): 1,
    ("docs/ENGINEERING-PLAYBOOK.md", "tests"): 1,
    ("docs/ENGINEERING-PLAYBOOK.md", "caps"): 1,
    ("docs/RELEASE-NOTES.md", "tests"): 2,  # fa + en, checked below
    ("docs/COMPETITOR-RESEARCH.md", "tests"): 2,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "tests"): 1,
    ("docs/COMPETITOR-RESEARCH.md", "caps"): 2,
    ("docs/RELEASE-NOTES.md", "caps"): 1,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "caps"): 2,
    ("docs/AGENT-WIRING.md", "caps"): 1,
    ("docs/OFFICE-CAPABILITIES.md", "caps"): 1,
    ("docs/OFFICE-EXECUTION-UPDATE.md", "caps"): 1,
    ("docs/CAPABILITY-COVERAGE.md", "caps"): 2,
    ("README.md", "keys"): 1,
    ("docs/ARCHITECTURE.md", "keys"): 1,
    ("docs/DIAGNOSTICS.md", "keys"): 1,
    ("docs/COMPETITOR-RESEARCH.md", "keys"): 2,
    ("docs/REQUIREMENTS-TRACEABILITY.md", "keys"): 1,
    ("docs/CAPABILITY-COVERAGE.md", "keys"): 1,
    ("docs/CAPABILITY-10X.md", "corpus"): 1,
    ("docs/CAPABILITY-10X.md", "exercises"): 1,
    ("docs/CAPABILITY-10X.md", "exercise_modes"): 1,
    ("docs/TRAINING-MODES.md", "corpus"): 1,
    ("docs/TRAINING-MODES.md", "exercises"): 1,
    ("docs/TRAINING-MODES.md", "exercise_modes"): 1,
}


def scan():
    """(file, class, value, raw) for every count claim in every doc."""
    claims = []
    for path in sorted(ROOT.rglob("*.md")):
        relative = path.relative_to(ROOT).as_posix()
        if relative.startswith(".git/") or "/bin/" in relative \
                or "/obj/" in relative:
            continue
        text = path.read_text(encoding="utf-8", errors="ignore")
        for cls, patterns in PATTERNS.items():
            found = []  # (start, end, value, raw)
            for pattern in patterns:
                for m in re.finditer(pattern, text, re.M):
                    value = tuple(norm_number(g) for g in m.groups())
                    if len(value) == 1:
                        value = value[0]
                    # The confirm-class split "(61 Excel, 27 Word,
                    # 11 PowerPoint)" follows "host entries"; it is the
                    # high-risk subset, not the per-host totals.
                    if cls == "host_split" and "host entries" in \
                            text[max(0, m.start() - 60):m.start()]:
                        found.append((m.start(), m.end(),
                                      ("hr_split", value), m.group(0)))
                    else:
                        found.append((m.start(), m.end(), value, m.group(0)))
            # Overlapping patterns can match one mention twice; keep the
            # longest span so each mention counts once.
            found.sort(key=lambda item: (-(item[1] - item[0]), item[0]))
            kept = []
            for item in found:
                if any(item[0] < k[1] and k[0] < item[1] for k in kept):
                    continue
                kept.append(item)
            for _, _, value, raw in kept:
                if isinstance(value, tuple) and value and \
                        value[0] == "hr_split":
                    claims.append((relative, "hr_split", value[1], raw))
                else:
                    claims.append((relative, cls, value, raw))
        # Per-host table rows (README/playbook): label then number.
        for m in re.finditer(
                r"\| (Excel|Word|PowerPoint) capabilities \| "
                r"\*?\*?([0-9]+)", text):
            claims.append((relative, "host_heading",
                           (m.group(1), int(m.group(2))), m.group(0)))
        # Per-host headings in the coverage doc: "## Excel (161)".
        for m in re.finditer(r"^## (Excel|Word|PowerPoint) \(([0-9]+)\)",
                             text, re.M):
            claims.append((relative, "host_heading",
                           (m.group(1), int(m.group(2))), m.group(0)))
    return claims


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--test-log",
                        help="suite output log; docs test total must "
                             "equal its '== N passed, 0 failed ==' line")
    args = parser.parse_args()

    keys = actual_keys()
    caps = actual_capabilities()
    expected = {
        "caps": caps["total"],
        "host_split": caps["per_host"],
        "hr_split": caps["hr_per_host"],
        "keys": keys,
        "corpus": actual_corpus(),
    }

    actual_tests = None
    if args.test_log:
        log = pathlib.Path(args.test_log).read_text(
            encoding="utf-8", errors="ignore")
        m = re.search(r"== ([0-9]+) passed, ([0-9]+) failed ==", log)
        if not m:
            errors.append(f"{args.test_log}: no suite summary line found")
        elif int(m.group(2)) != 0:
            errors.append(f"suite has {m.group(2)} failures; docs test "
                          "total cannot be verified against a red suite")
        else:
            actual_tests = int(m.group(1))

    claims = scan()
    historical_seen = collections.Counter()
    current_counts = collections.Counter()
    test_values = collections.Counter()
    agreed_values = {"exercises": collections.Counter(),
                     "exercise_modes": collections.Counter()}

    for relative, cls, value, raw in claims:
        key = (relative, cls, value)
        if key in HISTORICAL:
            historical_seen[key] += 1
            continue
        if cls == "host_heading":
            host, count = value
            want = caps["per_host"][("Excel", "Word", "PowerPoint")
                                    .index(host)]
            if count != want:
                errors.append(f"{relative}: {raw!r} but registry has "
                              f"{want} {host} capabilities")
            continue
        if cls in agreed_values:
            agreed_values[cls][value] += 1
            current_counts[(relative, cls)] += 1
            continue
        if cls == "tests":
            test_values[value] += 1
            current_counts[(relative, cls)] += 1
            if actual_tests is not None and value != actual_tests:
                errors.append(
                    f"{relative}: docs claim {value:,} tests ({raw!r}) "
                    f"but the suite actually ran {actual_tests:,}")
            continue
        if value != expected[cls]:
            errors.append(f"{relative}: {raw!r} claims {value} but the "
                          f"actual {cls} count is {expected[cls]}")
        else:
            current_counts[(relative, cls)] += 1

    for cls, values in agreed_values.items():
        if len(values) > 1:
            errors.append(f"docs {cls} claims disagree with each other "
                          "(stale copy drift): " +
                          ", ".join(f"{v:,} x{n}" for v, n in
                                    sorted(values.items())))
        if not values:
            errors.append(f"no current {cls} claim found in any doc")
    if len(test_values) > 1:
        errors.append("docs test totals disagree with each other "
                      "(fa/en or file drift): " +
                      ", ".join(f"{v:,} x{n}" for v, n in
                                sorted(test_values.items())))
    if not test_values:
        errors.append("no current test-total claim found in any doc")

    for key, occurrences in HISTORICAL.items():
        if historical_seen[key] != occurrences:
            errors.append(f"historical allowlist stale: {key} expected "
                          f"{occurrences} occurrence(s), saw "
                          f"{historical_seen[key]} (update the doc or "
                          "the allowlist, deliberately)")
    for (relative, cls), minimum in REQUIRED.items():
        if current_counts[(relative, cls)] < minimum:
            errors.append(f"{relative}: expected at least {minimum} "
                          f"current {cls} claim(s), found "
                          f"{current_counts[(relative, cls)]}")

    # The release notes carry the count in both languages; require the
    # Persian-digit mention to exist, not just two Latin ones.
    release = read("docs/RELEASE-NOTES.md")
    if not re.search(rf"({GROUPED})[ \t]+تست\b", release):
        errors.append("docs/RELEASE-NOTES.md: Persian-digit test count "
                      "(fa section) is missing")
    if not re.search(rf"(?i:automated tests) \(({GROUPED})\)", release):
        errors.append("docs/RELEASE-NOTES.md: English test count "
                      "(en section) is missing")

    # Confirm/read-back arithmetic in the coverage doc must close
    # against the registry total.
    coverage = read("docs/CAPABILITY-COVERAGE.md")
    m = re.search(r"([0-9]+) of ([0-9]+) host entries", coverage)
    if not m or int(m.group(1)) != caps["high_risk"] \
            or int(m.group(2)) != caps["total"]:
        errors.append("docs/CAPABILITY-COVERAGE.md: confirm class must "
                      f"state {caps['high_risk']} of {caps['total']} "
                      "host entries")
    m = re.search(r"The other ([0-9]+) are routine", coverage)
    if not m or int(m.group(1)) != caps["total"] - caps["high_risk"]:
        errors.append("docs/CAPABILITY-COVERAGE.md: routine remainder "
                      f"must be {caps['total'] - caps['high_risk']}")
    m = re.search(r"Read-back class\.\*\* ([0-9]+) host entries", coverage)
    read_back = int(m.group(1)) if m else None
    m = re.search(r"The remaining\s+([0-9]+) have no in-Apply read-back",
                  coverage)
    if read_back is None or not m or \
            read_back + int(m.group(1)) != caps["total"]:
        errors.append("docs/CAPABILITY-COVERAGE.md: read-back class + "
                      f"remaining must add up to {caps['total']}")

    if errors:
        print("DOCS COUNT GATE FAILED")
        for error in errors:
            print(" -", error)
        return 1
    tests_note = (f"{actual_tests:,} tests (verified against suite log)"
                  if actual_tests is not None else
                  f"{next(iter(test_values)):,} tests (docs agree; "
                  "no suite log given)")
    print(f"Docs counts OK: {tests_note}, {caps['total']} capabilities "
          f"{caps['per_host']}, high-risk {caps['high_risk']} "
          f"{caps['hr_per_host']}, {keys} localization keys fa+en, "
          f"{expected['corpus']:,} corpus records, "
          f"{next(iter(agreed_values['exercises'])):,} exercises / "
          f"{next(iter(agreed_values['exercise_modes']))} exercise modes "
          "(docs agree).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
