# ADR-0006: The search index, and talking to Elasticsearch over plain HTTP

Date: 2026-12-26. Status: accepted.

## Context

ADR-0001 chose Elasticsearch for full-text search over 2.3 million contracts, with PostgreSQL as the source of truth. Three questions were left open: how the API talks to Elasticsearch, how the index is kept in step with a database that changes every week, and how Portuguese text is matched when people type without accents.

## Decision

- **Plain JSON over HTTP, no client library.** The project uses six calls: create an index, bulk, search, count, aliases and delete. They are sent with `HttpClient` and `System.Text.Json`, in the same JSON as the Elasticsearch documentation, so each request can be read and tried with curl. The official .NET client is a large typed layer over the same calls, and it changes with each major version.
- **Searches go to an alias (`contracts`), never to an index.** A full rebuild writes a new index (`contracts-<timestamp>`) with refreshes off, then moves the alias in one atomic step and deletes the old index. Searches never see a half-built index, and a failed rebuild leaves the old one in place.
- **Weekly updates send only what a run touched.** `contracts.touched_run_id` records the last run that inserted, changed, brought back or marked missing a contract. `search_index_state` stores the last run sent to the index. After each ingestion the worker sends the contracts touched since then: it indexes the current ones and deletes the ones that went missing. If the index is gone, it is rebuilt.
- **Individuals are never indexed** (ADR-0004). The documents carry companies and authorities only, so a person's name cannot be found by search (CA-06). Their names appear only on the contract page, as published, without their tax number.
- **Portuguese analysis that ignores accents:** lowercase, Portuguese stop words, accent folding, then `-oes` → `-ao`, then the light Portuguese stemmer. Folding before stemming makes «refeicoes» and «refeições» the same word. The `-oes` rule puts back the plural that folding breaks: «instalações», «instalacoes», «instalação» and «instalacao» all become `instalaca`.

## Measured

On the full data set, on a desktop PC with Elasticsearch 9.6 in Docker (1 GB heap):

| | |
|---|---|
| Full rebuild | 2,318,805 contracts in 165 s, worker peak memory 219 MB |
| Index size | 922 MB |
| Weekly update with nothing new | under 1 s |
| Search, 1,000 mixed queries, 8 at a time | median 47 ms, p95 145 ms, p99 247 ms (target CA-07: p95 under 1 s) |
| «refeições escolares», «refeicoes escolares», «refeição escolar», «refeicao escolar» | 5,353 contracts each |

The load test is `tools/loadtest/search_p95.py`. It was run on the same machine as the API, so it does not include network time.

## Consequences

- Each Elasticsearch call needs a test against a real Elasticsearch, since nothing is checked at compile time. The tests start one in Docker (Testcontainers), with security off, as in `docker-compose.yml`.
- Search documents keep the entity name they had when they were indexed. When the spelling chosen as an entity's display name changes, old documents keep the old one until the next full rebuild. The name is only displayed; filters use the entity id, which does not change.
- Security is off in local development only. A deployment has to turn it on, or keep Elasticsearch on a private network that only the API and the worker can reach.
- Changing the mapping or the analyzer means a full rebuild: about three minutes.
