# Branches and releases

| Branch | What happens on a push |
|---|---|
| `feature/...`, `fix/...` | The checks run and the downloads are built, nothing is published |
| `dev` | The same, then a **pre-release** on GitHub (`v0.4.0-dev.12`) |
| `main` | The same, then the version goes to **Thunderstore** and becomes a release on GitHub (`v0.4.0`) |

Work happens on `feature/...` and `fix/...` branches made from `dev` and is merged back into `dev`. `main` only gets merges from `dev`.

## Publish a version
1. On `dev`, raise `<Version>` in `SSMP/SSMP.csproj` and `SSMPServer/SSMPServer.csproj` (the same three numbers in both).
2. Write in `thunderstore/CHANGELOG.md` what is new, under a heading with that version.
3. Merge `dev` into `main` and push.

A push to `main` with a version that is already out publishes nothing. So changes to the README can go to `main` at any time, but
the page on Thunderstore only changes with a new version. If a run fails half way, "Re-run jobs" does the rest.
A version on Thunderstore cannot be replaced, only followed by a higher one.

Worlds have to open in later versions, and everybody in a game needs the same version: release rarely, and test an old world first.

## Set up once
1. GitHub, "Actions" tab: enable workflows (they are off in a new fork).
2. Thunderstore: log in, make the team `Saltymate8` under "Teams", then in the team "Service Accounts", "Add service account".
   The token (`tss_...`) is shown only once.
3. GitHub, "Settings", "Secrets and variables", "Actions", "New repository secret": name `THUNDERSTORE_TOKEN`, value the token.

Without the secret, a push to `main` stops before anything is published.

## By hand
`python3 tools/package.py` builds the same two zips into `artifacts/` (needs Python 3.11 and the .NET 10 SDK, not the game).
The name, description, categories and dependencies on Thunderstore are in `thunderstore/thunderstore.toml`.
The checks are in `tests/` and `tools/check_license_notices.py`.

## License duties
- Every file of the original that is changed gets a dated line at its top; the check fails without a notice.
- A release is tagged, so the exact source of each download stays available. Do not delete tags or rewrite `main` and `dev`.
- A new library or font goes into `THIRD-PARTY-LICENSES.md`.
