# ADR-0002: Weekly ingestion of every year, by checksum

Date: 2026-12-26. Status: accepted.

## Context

IMPIC replaces the yearly files every week. A contract is filed under the year it was signed, but it can be published years later: the 2012 file holds contracts published as late as 2024, and it was replaced on 20 December 2026. The dataset API gives a SHA-1 checksum for each file.

## Decision

1. Once a week, read the dataset API and compare each year's checksum with the last one loaded.
2. Download only the years whose checksum changed, and check the downloaded file against that checksum.
3. Read the JSON array as a stream and upsert each contract by `idcontrato`, in one transaction per year.
4. Store a hash of each contract's raw JSON. When it changes, record which fields changed, with old and new values.
5. Log every run: files read, contracts inserted, updated and unchanged, problems found, and duration.

## Consequences

- The current year is downloaded every week (about 70 MB). Older years only when they change.
- A failed year rolls back on its own and the other years are not affected.
- Contracts removed from a file are not deleted. They are marked as missing from the latest version, because a removal is itself worth seeing.
