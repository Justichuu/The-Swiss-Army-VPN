# Changelog

Every notable change to this project, newest first, written for the people who use it, not a list of commits.
Format: Keep a Changelog 2.0.0 (keepachangelog.com/en/2.0.0). Versions: ChuuVersion, tags invented in U's naming: up to 8 faces of 1, 0 and u with a dot (u.1.0u, 1u10.01uu).
Stages: experimental, staging (waiting for a Review yes), stable (HEAD at a version tag); manifests keep their formats.
A release moves everything under Unreleased to `## [VERSION] - YYYY-MM-DD`; empty sections are left out.
Each entry carries its tag: [W] witnessed, naming the run that showed it; [R] reasoned; [A] asserted.
Not checked says what was not, and the one thing that would settle it.

## [Unreleased]

### Added

### Changed

- The app's one 6,506-line file is 23 files in folders by part, the longest 753 lines, so a person or a bot reads one part. Asked 23 Jul 2026.
  Nothing the app does changed: built with the same compiler line, all 927 types, fields and methods match the old build's, instruction by
  instruction; one changed number, planted, is caught [W, 14 Dec 2026].

### Deprecated

### Removed

### Fixed

### Security

### Not checked

- scripts/Build-Release.ps1 itself after its one new line (/recurse over src/app). Run it once; the same line works when the compiler is called by hand.
