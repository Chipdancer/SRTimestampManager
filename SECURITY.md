# Security policy

## Reporting a vulnerability

Report suspected vulnerabilities privately through
[GitHub security advisories](https://github.com/Chipdancer/SRTimestampManager/security/advisories/new).
Do not open a public issue for a vulnerability that could expose users or their local files.

Include the affected command, the version from `srm --version`, the platform, and the
smallest reproduction you can share. Please allow time for a fix before disclosing the issue.

## Supported versions

Security fixes go to the latest release on `main`. Older releases are not maintained.

## What the tools touch

The tools read and write files under the Synth Riders custom content directory and the
per-user application data directory. They download archives from SynthRiderz and fallback
sources, and they update the local SynthDB SQLite database. They do not run downloaded
content, and they do not send local file contents to a remote service.

## Security controls in the repository

- CodeQL runs on every push, pull request, and a weekly schedule.
- NuGet audit checks direct and transitive packages during restore; known vulnerable
  packages fail the build. Pull requests also run GitHub dependency review and fail on
  high-severity additions.
- CI checks formatting and analyzers with warnings treated as errors.
- Paths are checked after resolving symbolic links before downloads, copies, and moves.
- Archive metadata entries have a size limit before they are parsed.
- Downloads larger than 2 GiB are refused, and partial downloads are removed on failure.
- SynthDB writes are refused while a live Synth Riders process is running, and database
  updates are transactional with a backup.
- A per-user lock file prevents two tools from updating the shared database or content at
  the same time. The OS releases it on a crash.
- `library.sqlite` writes are serialized, use a same-directory temporary file, replace the
  primary atomically, and recover from a backup when the primary is unreadable.
- Release archives are built by one script and published with `SHA256SUMS.txt`.

## Hardening for users

- Keep the tools in a directory only you can write to.
- Verify `SHA256SUMS.txt` before running a release archive.
- Close Synth Riders before updating SynthDB.
- Do not run the tools as an administrator or root unless the game installation requires it.
