#!/usr/bin/env python3
"""Preflight gate: stale OMNIX registration cleanup (v0.1, PR209).

Root cause this pins: the VSTO build registers development add-ins
(HKCU\\Software\\Microsoft\\Office\\<Host>\\Addins\\OMNIX.<Host>, manifest
pointing into the build output, exact FriendlyName/Description pair)
for Excel/Word/PowerPoint. On an Office-less CI runner that
registration is stale for every host. build.yml ran the maintenance
script with -AuditOnly, which by design removes nothing, so the audit
failed all three hosts with "stale OMNIX registration but no supported
Office host was detected"; windows-smoke Phase A likewise started
from the polluted registry. The fix exercises the product stale-
removal path (maintenance repair with no Office) before auditing /
before the installer-refusal assertions, and proves no OMNIX Addins
key of any shape remains.

Class audit pinned here, so the same defect cannot return in a sibling
shape:
  * one ownership predicate everywhere (maintenance, installer
    duplicate sweep, post-install-verify): exact manifest OR manifest
    referencing OMNIX.<Host>.vsto OR the exact shipped
    FriendlyName/Description pair. Pair-AND-manifest stranded partial
    keys (pair-only, manifest-only) through every cleanup pass.
  * duplicate enumeration walks every per-user Addins root
    (canonical, legacy 16.0/15.0, WOW6432Node residue), not only the
    canonical root, in maintenance, installer and verify.
  * installer canonical/legacy removal also takes the partial own key
    (exact pair, Manifest value lost) while preserving another
    installation's live canonical registration.
  * HKLM all-users OMNIX keys (both registry views) are audited and
    reported by maintenance/verify, never silently passed and never
    deleted by the limited per-user paths. OMNIX is manifest-based
    VSTO: no ProgID/CLSID COM registration exists to clean.
  * CI removes stale build registration via maintenance repair before
    the AuditOnly audit (build.yml) and before Phase A
    (windows-smoke.yml), asserting zero OMNIX* keys for all hosts.

Mutation proof: --self-test reintroduces each historical bug pattern
into in-memory copies and requires this gate to FAIL on every one.
Run: python3 build/check-registration-cleanup.py [--self-test]
"""
import pathlib
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent

FILES = {
    "maint": "build/office-registration-maintenance.ps1",
    "installer": "installer/installer.iss",
    "verify": "build/post-install-verify.ps1",
    "build_yml": ".github/workflows/build.yml",
    "smoke": ".github/workflows/windows-smoke.yml",
}


def load():
    return {k: (ROOT / v).read_text(encoding="utf-8-sig")
            for k, v in FILES.items()}


def evaluate(t):
    """Return list of failure labels for the given file texts."""
    failures = []

    def need(cond, label):
        if not cond:
            failures.append(label)

    maint, inst, verify = t["maint"], t["installer"], t["verify"]
    build_yml, smoke = t["build_yml"], t["smoke"]

    # --- one ownership predicate, no pair-AND-manifest stranding ---
    need("Get-AddinsRootPaths" in maint,
         "maint: duplicate sweep walks every per-user Addins root")
    for root in ("Office\\$HostName\\Addins",
                 "Office\\16.0\\$HostName\\Addins",
                 "Office\\15.0\\$HostName\\Addins",
                 "WOW6432Node\\Microsoft\\Office\\$HostName\\Addins"):
        need(root in maint, "maint: Addins root enumerated: " + root)
    need('if ($manifest.IndexOf("OMNIX.$HostName.vsto"' in maint,
         "maint: manifest-referencing-host alone proves ownership")
    need("-and\n        $manifest.IndexOf" not in maint,
         "maint: pair-AND-manifest predicate (partial-key stranding) gone")
    need("Get-MachineRegistrationKeyCount" in maint and
         "MachineRegistrationCount" in maint and
         "RegistryView]::Registry64" in maint and
         "RegistryView]::Registry32" in maint,
         "maint: HKLM all-users keys audited in both registry views")
    need("administrator must remove the all-users deployment" in maint,
         "maint: HKLM keys fail named, never silently passed/deleted")
    need("StaleRemovedCount" in maint and
         "has stale OMNIX registration but no supported Office host" in maint,
         "maint: stale branch removes owned keys with no Office")

    # --- installer mirrors roots + partial canonical key ---
    need("RemoveDuplicateAddinKeysInRoot" in inst,
         "installer: duplicate sweep factored per Addins root")
    for root in ("Software\\Microsoft\\Office\\16.0\\' + Host + '\\Addins",
                 "Software\\Microsoft\\Office\\15.0\\' + Host + '\\Addins",
                 "Software\\WOW6432Node\\Microsoft\\Office\\' + Host + '\\Addins"):
        need(root in inst, "installer: Addins root swept: " + root)
    need("Partial own key" in inst and "else if Actual = ''" in inst,
         "installer: pair-only canonical key (Manifest lost) removed")
    need("preserved registration owned by another installation" in inst,
         "installer: another installation's live canonical preserved")

    # --- verify shape covers legacy/WOW duplicates + HKLM ---
    need("HKCU:\\Software\\WOW6432Node\\Microsoft\\Office\\$hostName\\Addins" in verify,
         "verify: WOW6432Node duplicate root checked")
    need("Office\\16.0\\$hostName\\Addins" in verify and
         "Office\\15.0\\$hostName\\Addins" in verify,
         "verify: legacy duplicate roots checked")
    need("all-users (HKLM) OMNIX add-in key exists" in verify and
         "HKLM:\\SOFTWARE\\WOW6432Node\\Microsoft\\Office\\$hostName\\Addins"
         in verify,
         "verify: HKLM both views are a named shape failure")

    # --- CI: stale removal before audit / Phase A, all hosts/roots ---
    need("office-registration-maintenance-stale-removal.json" in build_yml,
         "build.yml: stale-removal run precedes the audit")
    need("stale-removal.json" in build_yml and
         "`\n            -AuditOnly" in build_yml and
         build_yml.index("stale-removal.json") <
         build_yml.index("`\n            -AuditOnly"),
         "build.yml: repair (removal) runs before -AuditOnly")
    need("stale OMNIX Addins keys remain" in build_yml and
         "WOW6432Node\\Microsoft\\Office\\$hostName\\Addins" in build_yml,
         "build.yml: zero OMNIX* keys asserted, all hosts/roots")
    need("Phase A prep: remove stale build registration" in smoke,
         "smoke: stale build registration removed before Phase A")
    need("Phase A prep: remove stale" in smoke and
         "Phase A: Lite installer refuses" in smoke and
         smoke.index("Phase A prep: remove stale") <
         smoke.index("Phase A: Lite installer refuses"),
         "smoke: stale removal precedes installer-refusal assertions")
    need("unexpected OMNIX Addins keys created" in smoke,
         "smoke: Phase A asserts no OMNIX* key of any shape created")
    return failures


MUTATIONS = [
    # (label, file key, old, new) -- each reintroduces a historical bug.
    ("audit-only CI (no stale removal before audit)", "build_yml",
     "office-registration-maintenance-stale-removal.json",
     "office-registration-maintenance-audit.json"),
    ("pair-AND-manifest ownership strands partial keys", "maint",
     "if ($manifest.IndexOf(\"OMNIX.$HostName.vsto\"",
     "if ($false -and\n        $manifest.IndexOf(\"OMNIX.$HostName.vsto\""),
    ("canonical-root-only duplicate sweep (maint)", "maint",
     "WOW6432Node\\Microsoft\\Office\\$HostName\\Addins",
     "Microsoft\\Office\\$HostName\\Addins"),
    ("canonical-root-only duplicate sweep (installer)", "installer",
     "Software\\WOW6432Node\\Microsoft\\Office\\' + Host + '\\Addins",
     "Software\\Microsoft\\Office\\' + Host + '\\Addins"),
    ("HKLM audit dropped (silent all-users pass)", "maint",
     "Get-MachineRegistrationKeyCount", "Get-UnusedMachineCount"),
    ("partial canonical key preserved forever", "installer",
     "else if Actual = ''", "else if Actual = 'never'"),
    ("verify canonical-root only", "verify",
     "HKCU:\\Software\\WOW6432Node\\Microsoft\\Office\\$hostName\\Addins",
     "HKCU:\\Software\\Microsoft\\Office\\$hostName\\Addins"),
    ("smoke Phase A from polluted registry", "smoke",
     "Phase A prep: remove stale build registration",
     "Phase A prep: (removed)"),
]


def main():
    texts = load()
    failures = evaluate(texts)
    for label in failures:
        print("FAIL " + label)
    if failures:
        print("OMNIX REGISTRATION-CLEANUP GATE: FAIL (%d)" % len(failures))
        return 1
    print("PASS stale registration cleanup: one ownership predicate, "
          "every HKCU Addins root, HKLM audited both views, "
          "CI removes stale build keys before audit/Phase A")
    if "--self-test" in sys.argv:
        for label, key, old, new in MUTATIONS:
            if old not in texts[key]:
                print("FAIL mutation anchor missing: " + label)
                return 1
            mutated = dict(texts)
            mutated[key] = texts[key].replace(old, new)
            if not evaluate(mutated):
                print("FAIL mutation survived gate: " + label)
                return 1
            print("PASS mutation caught: " + label)
        print("OMNIX REGISTRATION-CLEANUP GATE: PASS "
              "(%d mutations caught)" % len(MUTATIONS))
    else:
        print("OMNIX REGISTRATION-CLEANUP GATE: PASS")
    return 0


if __name__ == "__main__":
    sys.exit(main())
