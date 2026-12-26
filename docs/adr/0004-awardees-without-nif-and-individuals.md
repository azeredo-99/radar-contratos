# ADR-0004: Awardees without a NIF, and individuals

Date: 2026-12-26. Status: accepted.

## Context

In the 2026 file, 28,704 awardee entries have «-» instead of a NIF. Many are foreign companies, but many are people's full names. NIFs starting with 1, 2, 3 or 45 also belong to individuals. The data is public, but turning it into searchable profiles of people goes beyond what publishing a contract needs.

## Decision

- Awardees without a valid NIF are stored on the contract and never merged into an entity.
- Individuals, whether found by NIF prefix or by having no NIF, appear only on the contract page. They have no entity page, are not indexed for name search and do not appear in rankings or signals.
- The contract page shows the name as published, with a link to the official record.

## Consequences

- Some companies without a NIF are treated like individuals. That errs on the side of privacy, and the data-quality page counts them.
- Totals per supplier leave these contracts out, and the pages say so.
