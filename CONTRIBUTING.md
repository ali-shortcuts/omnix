# Contributing to OMNIX

Thanks for helping improve OMNIX, a native **C# / WPF / VSTO** AI add-in for
Microsoft Excel, Word, and PowerPoint. Contributions in **English or Persian
(فارسی)** are both welcome.

Please read the [Code of Conduct](CODE_OF_CONDUCT.md) before participating.
For help or bug reports, see [SUPPORT.md](SUPPORT.md).

## Ways to contribute

- Report a bug (attach `omnix-bugs.json` — see [SUPPORT.md](SUPPORT.md)).
- Suggest a feature or a database template for a real local use case.
- Improve the Persian or English localization.
- Fix a bug, add a test, or improve the documentation.
- Test on real Windows/Office and report exactly what you saw. Real-machine
  evidence is especially valuable: green CI alone does not prove that the
  add-in works inside desktop Office.

## Development setup

OMNIX targets Windows desktop Office, so full development needs:

- Windows with desktop Microsoft Office (Excel, Word, PowerPoint)
- Visual Studio with the Office/VSTO development workload
- .NET Framework 4.8

Open `OMNIX.sln`, build, and run the add-in in the Office host you changed.
Pure-logic parts (for example the database engine) can also be worked on
without Office by running the tests.

## Tests

The test project lives in `tests/OMNIX.DatabaseTests`. Run it before opening
a pull request and make sure it passes:

```text
dotnet run --project tests/OMNIX.DatabaseTests/OMNIX.DatabaseTests.csproj -c Release
```

(The suite is a console runner, not a `dotnet test` project; it prints
one PASS/FAIL line per check and exits non-zero on any failure.)

Rules for tests:

- Add or update a test for every behavior change, especially database
  generation: sheets, formulas, drop-downs, dates, and number formats must be
  verified, not assumed.
- Never use a real API key, a real user document, or personal data in a test
  or fixture. Use synthetic data only.
- A passing test suite is necessary but not sufficient for UI/VSTO changes:
  say in the pull request whether you also tested in real Excel, Word, or
  PowerPoint, and on which Windows/Office versions. If you could not, say so
  plainly instead of implying it was verified.

## Project rules

- **Version numbers are always two numbers** (for example `v0.1`), everywhere
  user-visible: release names, docs, in-program text, and changelogs. Never
  add a third number segment. A docs guard test enforces this (third-party
  and internal-schema versions are allowlisted there with a reason). Do not
  bump the version in a pull request; version changes are the maintainer's
  decision.
- **Localization:** user-facing text exists in Persian (`fa`) and English
  (`en`). When you add or change a string, update both languages, and keep
  Persian text correct in right-to-left layout while English stays
  left-to-right.
- **Privacy first:** OMNIX sends only the minimum Office context a request
  needs, and only according to the user's privacy mode. Do not add telemetry,
  tracking, or new data collection, and do not weaken the privacy gate.
  Learning recipes stay local and structure-only; sharing/fetching the
  knowledge pack is explicit-click and user-reviewed (docs/LEARNING.md) —
  never make either automatic.
- **No secrets:** never commit API keys, tokens, passwords, or private
  documents. If you find one committed, tell the maintainer privately (see
  Security below) instead of quoting it in a public issue.
- **Keep changes focused:** one pull request, one purpose. Match the existing
  code style and naming in the file you are editing.

## Pull requests

1. Fork the repository and create a branch from `main`.
2. Make your change, add tests, and update both localizations if text changed.
3. Run `tests/OMNIX.DatabaseTests` and confirm it passes.
4. Open the pull request with a clear title and a short description:
   what changed, why, how you tested it, and whether real Office was involved.
5. Respond to review comments; small, well-explained changes merge fastest.

By contributing, you agree that your contribution is licensed under the
project's [MIT License](LICENSE).

## Security

Do **not** report security vulnerabilities in a public issue or pull request.
Report them privately through GitHub's private vulnerability reporting:
<https://github.com/ali-shortcuts/omnix/security/advisories/new>
