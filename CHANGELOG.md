# Changelog

Every notable change to this project, newest first, written for the people who use it, not a list of commits.
Format: Keep a Changelog 2.0.0 (keepachangelog.com/en/2.0.0). Versions: ChuuVersion, tags invented in U's naming: up to 8 faces of 1, 0 and u with a dot (u.1.0u, 1u10.01uu).
Stages: experimental, staging (waiting for a Review yes), stable (HEAD at a version tag); manifests keep their formats.
A release moves everything under Unreleased to `## [VERSION] - YYYY-MM-DD`; empty sections are left out.
Each entry carries its tag: [W] witnessed, naming the run that showed it; [R] reasoned; [A] asserted.
Not checked says what was not, and the one thing that would settle it.

## [Unreleased]

### Changed

- The app's one 6,506-line file is 23 files in folders by part, the longest 753 lines, so a person or a bot reads one part. Asked 23 Jul 2026.
  Nothing the app does changed: built with the same compiler line, all 927 types, fields and methods match the old build's, instruction by
  instruction; one changed number, planted, is caught [W, 14 Dec 2026].
- README lists what the app and a build need, the two main buttons, what stops the kill switch arming, and what Live monitor contacts
  [R, 2026-12-14, read from the source].

### Fixed

- Eye colours for Disconnected, Connecting and Internet blocked, the status line colours and layout, and the first-day advice now match
  the app's code [R, 2026-12-14].
- The download name in README and Start here matches the dotted name GitHub gives release files [R, 2026-12-14].
- The Docker page and the WireGuard note in PROOF.idm now say what is and is not built [R, 2026-12-14].
- The scrubber redacts a password or other named secret written with a quoted key or a quoted value with spaces, as in JSON
  [R, 2026-12-14; W, 2026-12-17: tests/Test-StatePhaseScrubber.py PASS].
- The scrubber reads a dump kept under a folder named artifacts; it used to read nothing there and call it safe
  [W, 2026-12-17: Test-StatePhaseScrubber.py fails on the old code, passes now].
- Scrubber --scan-only judges the source it read, so a dump holding a password is no longer called safe to share
  [W, 2026-12-17].
- A server name that ends in a number, such as 127.1, is refused; Windows can read it as an IP address and slip past the
  loopback rule [W for the Python mirror, 2026-12-17; R for the C# and PowerShell copies].
- Tests run on Ubuntu and Windows on every pull request, with Pester tests for the PowerShell helpers [R; CI is the witness].

### Not checked

- scripts/Build-Release.ps1 itself after its one new line (/recurse over src/app). Run it once; the same line works when the compiler is called by hand.
- The 2026-12-14 lines tagged [R]: no command was run. Running tests/Test-StatePhaseScrubber.py and the build would settle the code ones.
