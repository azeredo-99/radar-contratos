# ADR-0003: Entities identified by NIF

Date: 2026-12-26. Status: accepted.

## Context

Names do not identify entities: in 2012, 1,369 NIFs appear with six or more spellings, and one company with 158. NIFs are almost always valid for contracting authorities, and valid for about 89% of awardee entries in 2026.

## Decision

- An entity is one valid Portuguese NIF (check digit verified), or a foreign identifier together with its country code.
- Every spelling is kept, with the number of contracts and the last date it was used.
- The display name is the spelling used most often in the last two years. Ties go to the most recent one.
- Names are never used to merge entities automatically.

## Consequences

- Two NIFs of the same group of companies stay separate. That is correct: they are separate legal entities.
- A typo in a NIF creates a separate entity. The data-quality page lists NIFs that appear only once, so this can be seen.
