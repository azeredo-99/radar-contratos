# ADR-0005: SQL migrations, and loading through COPY and a merge

Date: 2026-12-26. Status: accepted.

## Context

A yearly file holds up to about 250,000 contracts, and the full history 2.3 million. ADR-0001 planned EF Core for the relational model. Inserting or comparing contracts one at a time through an ORM would take hours, and the comparison of old and new versions is a set operation.

## Decision

- **The ingestion writes with Npgsql directly.** Each file is copied into a temporary staging table with binary `COPY`, then merged into `contracts` with a few set-based statements in the same transaction: classify (new, changed, unchanged, missing), record changed fields, insert, update, replace parties.
- **A contract counts as changed only if its JSON differs**, compared as `jsonb`. The SHA-256 of the raw text is checked first, because it is cheap.
- **Each contract records the parser version that produced its columns** (`parse_version`, migration 0007). When the parser reads the same JSON differently, for example after the text cleaning, the next run loads the years that still have older contracts, even if their file did not change, and refreshes the parsed columns and parties. A re-read is not a change: nothing goes to `contract_changes` and `changed_run_id` stays, but `touched_run_id` moves so the search index picks it up.
- **The schema lives in plain SQL files** (`Storage/Migrations`), applied in order by a small migrator under an advisory lock. EF Core can still be used by the API to read, mapping to these tables.

## Consequences

- The merge logic is in SQL, so it is tested against a real PostgreSQL (Testcontainers), not with mocks.
- Schema changes are written by hand, in SQL. That is more work than generated migrations, and it keeps every change reviewable.
