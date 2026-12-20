# Security Policy

## Supported versions

| Version | Supported |
| ------- | --------- |
| v0.1    | ✅ Yes    |
| Older / unreleased builds | ❌ No |

Only the current **v0.1** release receives security fixes. Please update to
the latest v0.1 build before reporting an issue, and include the exact build
you tested in your report.

## Reporting a vulnerability

**Do not open a public GitHub issue for a security vulnerability.**

Report it privately through GitHub Security Advisories:

1. Go to the repository's **Security** tab.
2. Choose **Advisories → Report a vulnerability**
   (or open <https://github.com/ali-shortcuts/omnix/security/advisories/new>).
3. Describe the issue, the affected version (v0.1), the Windows and Office
   versions involved, and clear steps to reproduce it.

Private reporting keeps users safe while a fix is prepared. Please do not
post exploit details, API keys, personal documents, or diagnostic files
containing private data in public issues, discussions, or pull requests.

You can expect an acknowledgement of a private report, an assessment of
whether it is accepted, and — for accepted reports — a fix in a v0.1 update
with credit in the release notes if you would like it.

## Scope

OMNIX is a Microsoft Office add-in that talks to AI providers configured by
the user. Reports that are especially useful include:

- API keys or other credentials being stored, logged, or exported in
  plaintext.
- A model response or a custom-provider endpoint causing OMNIX to read,
  write, or send data outside what the user asked for.
- Path traversal, unsafe file handling, or bypasses of the endpoint/SSRF
  protections.
- Knowledge-pack or update content being accepted without proper integrity
  checks.

Issues in a third-party AI provider's own service should be reported to that
provider. A model producing wrong or low-quality output is a bug, not a
security vulnerability — please use the normal bug report form for that.

## Hardening details

For how OMNIX protects API keys, validates custom-provider endpoints,
restricts file paths, and verifies knowledge packs, see
[docs/SECURITY.md](docs/SECURITY.md).
