# Agent notes

## Spelling

Use American spelling everywhere: interface text, messages, the README and docs, the changelog, comments and new code (color, favorite, catalog, license, organize, recognize, center, gray, canceled, behavior). Don't rename existing identifiers, settings keys, file names, database fields or command-line options just to change their spelling, because saved data and scripts depend on them; if one has to change, keep the old name working.

## Install files

Keep only the newest build of each install file on disk. `prune-installers.ps1` removes older Setup files from `artifacts` after each successful build; preview it with `-WhatIf`. When adding a new kind of versioned build output, add it to that script. Published GitHub releases are separate and stay.

## Testing never appears on Dan's screen

Tests must never put a window on Dan's screen, take focus, play sound through the speakers, or use the mouse, keyboard or clipboard. Run real-app tests on a separate hidden Windows desktop or without windows, and report anything that could not be tested that way. Python's subprocess ignores STARTUPINFO.lpDesktop: start the program with CreateProcessW and lpDesktop set, and confirm from inside the started program that it runs on the hidden desktop. (Dan, 2026-12-29)
