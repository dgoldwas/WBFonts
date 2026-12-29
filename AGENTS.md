# Agent notes

## Spelling

Use American spelling everywhere: interface text, messages, the README and docs, the changelog, comments and new code (color, favorite, catalog, license, organize, recognize, center, gray, canceled, behavior). Don't rename existing identifiers, settings keys, file names, database fields or command-line options just to change their spelling, because saved data and scripts depend on them; if one has to change, keep the old name working.

## Install files

Keep only the newest build of each install file on disk. `prune-installers.ps1` removes older Setup files from `artifacts` after each successful build; preview it with `-WhatIf`. When adding a new kind of versioned build output, add it to that script. Published GitHub releases are separate and stay.
