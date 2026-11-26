---
status: accepted
---

# Embedded SQLite for Unified Local Persistence

We use an embedded SQLite database (`%APPDATA%\ClovePet\clovepet.db`, via `Microsoft.Data.Sqlite` in WAL mode) for all local persistence—configuration, Skill permission toggles, Vitality State, Skill execution logs, and future AI Brain memory—rather than flat JSON files.

## Considered Options

- **Flat JSON files**: Zero native dependencies and human-readable, but requires separate storage mechanisms later once Skill audit history, routine logs, and LLM conversation memory are added.
- **Embedded SQLite (WAL mode)**: Single-file, serverless, transactional storage with negligible idle CPU/RAM overhead when writes are debounced and asynchronous, providing a unified persistence foundation from Phase 0 through future AI Brain integration.

## Consequences

- The project adds `Microsoft.Data.Sqlite` (and its lightweight `e_sqlite3` native bundle) as a core dependency.
- All database I/O must run off the Godot main thread (async + write debouncing) so disk flushes never stall rendering or Win32 event handling.
