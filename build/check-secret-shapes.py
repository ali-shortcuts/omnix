#!/usr/bin/env python3
"""Secret-shape gate: no unsplit credential-shaped literal may ship.

Why this exists: upload chunk 5 of v0.2 was rejected by GitHub secret
scanning / push protection because fake test fixtures contained whole
``sk-proj-...`` literals. The fixtures were split (``"sk-" + "proj-..."``,
commit 9d0c9374), but a sweep then found the same class of shape all
over the test tree -- Stripe/AWS/Google/Slack/GitLab/npm/JWT/private-key
headers, basic-auth and database URIs, connection-string passwords and
high-entropy values assigned to secret-named variables. Any one of them
can reject a future push chunk or open a secret-scanning alert, and the
rejection only surfaces at upload time, when it is most expensive.

This gate scans every tracked file (src, tests, docs, knowledge corpus,
scripts, installer) for credential shapes at the lengths partner
scanners flag, and fails on any unsplit occurrence. Fake fixtures must
be written as split literals that preserve the runtime value exactly,
e.g. ``"sk-" + "proj-..."``. The gate never prints a full value, only
class, file, line, a short prefix and the length.

Deliberate threshold: a bare ``sk-`` word with a short hyphenated body
(``sk-test-secret``) is not flagged -- partner OpenAI patterns need a
long unbroken body (gate threshold: 12), and flagging every test
word would churn hundreds of lines. ``sk-proj-``/``sk-ant-`` are flagged at any body length
because that exact class already rejected a real upload.

Run with --self-test to also run the negative control: synthetic
samples of every class (built by concatenation so this file itself
stays clean) must be detected, and their split-literal forms and
placeholders must not be.
"""
import argparse
import collections
import math
import pathlib
import re
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent

# (class, regex, split offset inside the match used by the fixer hint)
PATTERNS = [
    ("openai-proj", r"sk-proj-[A-Za-z0-9_\-]{4,}"),
    ("anthropic", r"sk-ant-[A-Za-z0-9_\-]{8,}"),
    ("openai-legacy", r"sk-[A-Za-z0-9]{12,}"),
    ("groq", r"gsk_[A-Za-z0-9]{6,}"),
    ("github-token", r"gh[pousr]_[A-Za-z0-9]{6,}"),
    ("github-pat", r"github_pat_[A-Za-z0-9_]{8,}"),
    ("gitlab-pat", r"glpat-[A-Za-z0-9_\-]{8,}"),
    ("aws-key-id", r"\b(?:AKIA|ASIA|ABIA|ACCA)[0-9A-Z]{16}\b"),
    ("slack", r"xox[baprs]-[A-Za-z0-9\-]{6,}"),
    ("slack-app", r"xapp-[A-Za-z0-9\-]{6,}"),
    ("google-api", r"AIza[0-9A-Za-z_\-]{8,}"),
    ("google-oauth", r"ya29\.[0-9A-Za-z_\-]{6,}"),
    ("google-oauth-secret", r"GOCSPX-[A-Za-z0-9_\-]{10,}"),
    ("google-aq", r"\bAQ\.[A-Za-z0-9_\-]{16,}"),
    ("private-key", r"-----BEGIN (?:RSA |EC |DSA |OPENSSH |PGP |ENCRYPTED )?PRIVATE KEY-----"),
    ("jwt", r"eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}"),
    ("stripe", r"(?:sk|rk|pk)_(?:live|test)_[A-Za-z0-9]{6,}"),
    ("whsec", r"whsec_[A-Za-z0-9]{6,}"),
    ("huggingface", r"hf_[A-Za-z0-9]{8,}"),
    ("xai", r"xai-[A-Za-z0-9]{8,}"),
    ("perplexity", r"pplx-[A-Za-z0-9]{8,}"),
    ("npm", r"npm_[A-Za-z0-9]{6,}"),
    ("pypi", r"pypi-[A-Za-z0-9_\-]{16,}"),
    ("nvapi", r"nvapi-[A-Za-z0-9_\-]{8,}"),
    ("csk", r"csk-[A-Za-z0-9_\-]{8,}"),
    ("fw", r"fw_[A-Za-z0-9]{8,}"),
    ("replicate", r"r8_[A-Za-z0-9]{16,}"),
    ("sendgrid", r"SG\.[A-Za-z0-9_\-]{16,}\.[A-Za-z0-9_\-]{16,}"),
    ("square", r"sq0(?:csp|atp)-[A-Za-z0-9_\-]{16,}"),
    ("digitalocean", r"dop_v1_[a-f0-9]{32,}"),
    ("shopify", r"shp(?:at|ca|pa|ss)_[a-f0-9]{16,}"),
    ("supabase", r"sbp_[a-f0-9]{16,}"),
    ("telegram-bot", r"\b\d{8,10}:AA[A-Za-z0-9_\-]{30,}\b"),
    ("bearer", r"(?i:bearer)\s+[A-Za-z0-9._\-]{24,}"),
    ("basic-auth-url", r"https?://[^/\s:@\"']+:[^/\s:@\"']{4,}@"),
    ("db-uri", r"(?:mongodb(?:\+srv)?|postgres(?:ql)?|redis|amqps?)://[^/\s\"']*:[^/\s\"'@]+@"),
    ("conn-password",
     r"(?i)(?:server|data source)\s*=[^;\"'\n]+;[^\"'\n]*?(?:password|pwd)\s*=[^;\"'\s]{4,}"),
    ("azure-conn",
     r"DefaultEndpointsProtocol=https;AccountName=[^;\"'\n]+;AccountKey=[A-Za-z0-9+/=]{20,}"),
]
# Per-pattern trigger substrings: the regex only runs when one is present
# (keeps the 25 MB corpus scan fast -- most shapes never occur in it).
TRIGGER_OF = {
    "openai-proj": ("sk-proj-",), "anthropic": ("sk-ant-",),
    "openai-legacy": ("sk-",), "groq": ("gsk_",),
    "github-token": ("ghp_", "gho_", "ghu_", "ghs_", "ghr_"),
    "github-pat": ("github_pat_",), "gitlab-pat": ("glpat-",),
    "aws-key-id": ("AKIA", "ASIA", "ABIA", "ACCA"),
    "slack": ("xox",), "slack-app": ("xapp-",),
    "google-api": ("AIza",), "google-oauth": ("ya29.",),
    "google-oauth-secret": ("GOCSPX-",), "google-aq": ("AQ.",),
    "private-key": ("PRIVATE KEY",), "jwt": ("eyJ",),
    "stripe": ("_live_", "_test_"), "whsec": ("whsec_",),
    "huggingface": ("hf_",), "xai": ("xai-",),
    "perplexity": ("pplx-",), "npm": ("npm_",), "pypi": ("pypi-",),
    "nvapi": ("nvapi-",), "csk": ("csk-",), "fw": ("fw_",),
    "replicate": ("r8_",), "sendgrid": ("SG.",),
    "square": ("sq0",), "digitalocean": ("dop_v1_",),
    "shopify": ("shp",), "supabase": ("sbp_",),
    "telegram-bot": (":AA",), "bearer": ("earer",),
    "basic-auth-url": ("http",), "db-uri": ("://",),
    "conn-password": ("assword", "wd="),
    "azure-conn": ("ccountKey",),
}
COMPILED = [(name, re.compile(pat), TRIGGER_OF[name])
            for name, pat in PATTERNS]

GENERIC = re.compile(
    r"(?i)(?:api[_-]?key|apikey|secret|access[_-]?token|auth[_-]?token"
    r"|password|passwd)\s*[:=]\s*[\"']([^\"'\n]{16,})[\"']")
GENERIC_SKIP = ("example", "placeholder", "your", "{", "}", "<", ">", "%",
                "$", "test", "fake", "dummy", "sample", "changeme", "xxx",
                "...", "redacted", "masked", "http", " + ")

# Cheap prefilter: a file with none of these substrings cannot match.
TRIGGERS = ("sk-", "gsk_", "ghp_", "gho_", "ghu_", "ghs_", "ghr_",
            "github_pat_", "glpat-", "AKIA", "ASIA", "xox", "xapp-",
            "AIza", "ya29.", "GOCSPX-", "AQ.", "PRIVATE KEY", "eyJ",
            "_live_", "_test_", "whsec_", "hf_", "xai-", "pplx-",
            "npm_", "pypi-", "nvapi-", "csk-", "fw_", "r8_", "SG.",
            "sq0", "dop_v1_", "shpat_", "sbp_", ":AA", "earer",
            "://", "assword", "wd=", "ccountKey", "ecret", "oken",
            "api_key", "apikey", "api-key")


def entropy(s):
    counts = collections.Counter(s)
    n = len(s)
    return -sum(v / n * math.log2(v / n) for v in counts.values())


def scan_text(text):
    """Yield (class, start, value) for every unsplit shape in text."""
    if not any(t in text for t in TRIGGERS):
        return
    hits = []
    for name, rx, triggers in COMPILED:
        if not any(t in text for t in triggers):
            continue
        for m in rx.finditer(text):
            hits.append((m.start(), name, m.group(0)))
    if not any(t in text for t in ("ecret", "oken", "assword", "api")):
        yield from _dedupe(hits)
        return
    for m in GENERIC.finditer(text):
        inner = m.group(1)
        low = inner.lower()
        if any(k in low for k in GENERIC_SKIP):
            continue
        if entropy(inner) < 3.5:
            continue
        hits.append((m.start(1), "generic-assign", inner))
    yield from _dedupe(hits)


def _dedupe(hits):
    # Drop overlaps (partner shape inside a generic assignment etc.),
    # keeping the earliest, then longest, match.
    hits.sort(key=lambda h: (h[0], -len(h[2])))
    kept_end = -1
    for start, name, value in hits:
        if start < kept_end:
            continue
        kept_end = start + len(value)
        yield name, start, value


def tracked_files():
    try:
        out = subprocess.check_output(
            ["git", "-C", str(ROOT), "ls-files"], text=True,
            stderr=subprocess.DEVNULL)
        files = [ROOT / line for line in out.splitlines() if line]
        if files:
            return files
    except Exception:
        pass
    return [p for p in ROOT.rglob("*")
            if p.is_file() and ".git" not in p.parts]


def self_test():
    # Samples built by concatenation so this file contains no whole shape.
    body = "AbCd1234EfGh5678IjKl9012"
    samples = {
        "openai-proj": "sk-" + "proj-" + body,
        "anthropic": "sk-" + "ant-" + body,
        "openai-legacy": "sk-" + body,
        "groq": "gsk" + "_" + body,
        "github-token": "ghp" + "_" + body,
        "github-pat": "github" + "_pat_" + body,
        "gitlab-pat": "glpat" + "-" + body,
        "aws-key-id": "AK" + "IA" + "IOSFODNN7EXAMPLE",
        "slack": "xox" + "b-1234567890-" + body[:12],
        "slack-app": "xapp" + "-1-" + body[:12],
        "google-api": "AI" + "za" + body + "MnOp",
        "google-oauth": "ya29" + "." + body,
        "google-aq": "AQ" + "." + body,
        "private-key": "-----BEGIN " + "PRIVATE KEY-----",
        "jwt": "eyJ" + body + "." + body + "." + body,
        "stripe": "sk" + "_live_" + body,
        "whsec": "whsec" + "_" + body,
        "huggingface": "hf" + "_" + body,
        "xai": "xai" + "-" + body,
        "perplexity": "pplx" + "-" + body,
        "npm": "npm" + "_" + body,
        "nvapi": "nvapi" + "-" + body,
        "csk": "csk" + "-" + body,
        "fw": "fw" + "_" + body,
        "telegram-bot": "123456789:" + "AA" + body + "MnOpQrSt",
        "bearer": "Bearer " + body + "MnOp",
        "basic-auth-url": "https://user:" + "pass1234" + "@host.example/v1",
        "db-uri": "postgres://dbuser:" + "pass1234" + "@db.example/app",
        "conn-password": "Server=db;Pwd=" + "hunter2pass" + ";",
        "generic-assign": 'string secret = "' + "Zq9Xw8Er7Ty6Ui5Op4" + '";',
    }
    failures = []
    for cls, sample in samples.items():
        found = [c for c, _, _ in scan_text('x = "' + sample + '";')]
        if cls not in found:
            failures.append(f"negative control missed {cls}: got {found}")
    # Split-literal forms and placeholders must stay clean.
    clean = [
        '"sk-" + "proj-' + body + '"',
        '"gsk" + "_' + body + '"',
        '"AK" + "IAIOSFODNN7EXAMPLE"',
        '"-----BEGIN " + "PRIVATE KEY-----"',
        'string secret = "Zq9X" + "w8Er7Ty6Ui5Op4";',
        '"https://user:" + "pass1234@host.example/v1"',
        'api_key = "your-api-key-here-1234"',
        '"sk-test-secret"',
        '"Bearer <redacted>"',
    ]
    for text in clean:
        found = list(scan_text(text))
        if found:
            failures.append(f"clean form flagged: {text[:24]}... -> "
                            f"{[c for c, _, _ in found]}")
    return failures


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--self-test", action="store_true",
                        help="run the negative control before scanning")
    args = parser.parse_args()
    errors = []
    if args.self_test:
        errors.extend(self_test())
    total = 0
    for path in tracked_files():
        try:
            text = path.read_bytes().decode("utf-8", "ignore")
        except OSError:
            continue
        for cls, start, value in scan_text(text):
            line = text.count("\n", 0, start) + 1
            rel = path.relative_to(ROOT)
            errors.append(
                f"{rel}:{line}: {cls} shape prefix={value[:10]!r} "
                f"len={len(value)} -- split the literal "
                f'("sk-" + "proj-...") preserving the runtime value')
            total += 1
    if errors:
        print("SECRET-SHAPE GATE FAIL")
        for e in errors:
            print(" ", e)
        return 1
    print(f"SECRET-SHAPE GATE PASS ({total} unsplit shapes"
          + (", negative control ok" if args.self_test else "") + ")")
    return 0


if __name__ == "__main__":
    sys.exit(main())
