# Radar de Contratos Públicos — specification v0.1

Status: draft, 26 December 2026. Data facts are in [data-profile.md](data-profile.md).

## 1. Problem

Portugal publishes every public contract on the Portal BASE, and IMPIC releases the whole set as open data every week. The data is complete but hard to use: the same company appears under dozens of spellings, prices are sometimes zero, awardees often have no tax number, and the files are hundreds of megabytes of JSON.

The Radar turns that data into something people can search and follow: who buys what, from whom, by which procedure, and how that changes over time.

## 2. Users

| User | What they need |
|---|---|
| A local business | To see what its municipality buys, and to be alerted to new contracts of its type |
| A journalist or a citizen | To look up an authority or a supplier and see its contracts, with links back to the official source |
| A recruiter or interviewer | To understand quickly what was built and why, from the README and a live demo |

## 3. Scope

### Version 1

1. **Weekly ingestion** of all fifteen yearly files, with change detection and a log of each run.
2. **Entity resolution** by NIF: one page per contracting authority and per company, with every spelling found.
3. **Search** over contracts by text, CPV, municipality, procedure, price range and date.
4. **Contract page** with every field as published, plus a link to the record on base.gov.pt.
5. **Authority and supplier pages:** totals by year, by procedure and by CPV, and their most frequent counterparts.
6. **Data-quality page:** counts of missing NIFs, zero prices, name variants and other problems, per year and per run.
7. **Alerts by email** for a saved search, sent after each weekly run.
8. **Signals,** shown as facts and never as accusations. For example: an authority that awarded the same supplier several direct awards close to the legal threshold. Each signal has a written definition, and its page says that a signal is not evidence of wrongdoing.

### Later

- Classification of contract objects with a language model, with an evaluation set and cost per contract (see the AI note in §9).
- Tender announcements (a separate dataset), so alerts can arrive before a contract is signed.
- A public API with rate limits.

### Not doing

- Scraping base.gov.pt or using the restricted Portal BASE API. Only the open-data files are used.
- Judging whether a contract is legal.
- Profiles, rankings or name search for private individuals (see ADR-0004).

## 4. Functional requirements

| ID | Requirement |
|---|---|
| RF-01 | Once a week, read each year's checksum from the dataset API and download only the files that changed |
| RF-02 | Load a file in one transaction per year: insert new contracts, update changed ones, and record which fields changed |
| RF-03 | A run that fails halfway leaves the previous data intact, and the next run starts again cleanly |
| RF-04 | Each run is logged with the files read, the counts inserted, updated and unchanged, the problems found and the duration |
| RF-05 | Entities are identified by valid NIF. The display name is the most frequent recent spelling; every spelling is kept |
| RF-06 | Awardees without a valid NIF are stored per contract and never merged with each other |
| RF-07 | Search returns results in under a second for the 95th percentile of queries on the full data set |
| RF-08 | Every page with data shows the date of the last successful run and links to the official source |
| RF-09 | An alert sends at most one email per run, listing only contracts new since the previous run |
| RF-10 | Each signal has a definition page with its rule, its threshold and its known limitations |

## 5. Data rules

- **The source is never edited.** The raw JSON of each contract is kept as received. Cleaned fields are stored next to it, with the rule that produced them.
- **Contract price** = `precoContratual`. `PrecoTotalEfetivo` is shown only when it is filled.
- **Labels** (procedure, regime, contract type) are stored as published, and grouped only through an explicit mapping table.
- **Dates** are stored as dates without a time zone, as published.
- **Natural persons:** a NIF starting with 1, 2, 3 or 45 identifies an individual. Their name appears only on the contract page and is not indexed for search (ADR-0004).

## 6. Non-functional requirements

| Area | Target |
|---|---|
| Full load | All fifteen years in under 30 minutes on the target server |
| Weekly run | Under 10 minutes when only the current year changed |
| Memory | Ingestion runs within 1 GB: files are read as a stream, never loaded whole |
| Tests | Domain rules unit-tested; ingestion and API tested against a real PostgreSQL and Elasticsearch in containers |
| Observability | Structured logs, traces and metrics through OpenTelemetry; a dashboard for runs and API latency |
| Hosting cost | €0 a month, apart from the domain |

## 7. Architecture

```
dados.gov.pt ──► Ingestion worker (.NET) ──► PostgreSQL ──► Indexer ──► Elasticsearch
                        │                         │                         │
                        └── run log, metrics      └──────── ASP.NET Core API ┘
                                                                   │
                                                          React web app
```

- **.NET 10 (LTS)**, C#. ASP.NET Core for the API, a Worker Service for ingestion and alerts.
- **PostgreSQL** is the source of truth: contracts, entities, spellings, runs and alerts.
- **Elasticsearch** is for search only. It is rebuilt from PostgreSQL whenever needed.
- **React with TypeScript and Vite** for the web app.
- **Docker Compose** for development and for the server. **GitHub Actions** for tests and builds.

Each choice is recorded in `docs/adr/`.

## 8. Acceptance criteria

| ID | Criterion |
|---|---|
| CA-01 | Loading the same file twice gives the same database, with zero changes recorded the second time |
| CA-02 | Killing the worker during a load and starting it again ends in the same state as an uninterrupted load |
| CA-03 | A contract whose price changes between two versions of a file is updated, and the change is recorded with both values |
| CA-04 | The 2026 file loads within the 1 GB memory limit |
| CA-05 | Every spelling of a NIF found in the data is listed on that entity's page |
| CA-06 | No page, search result or ranking shows an individual outside their contract pages |
| CA-07 | The 95th-percentile search time is under one second on the full data set, measured with a load test |
| CA-08 | An alert email lists exactly the new contracts that match the saved search |

## 9. AI note

A language model is not part of version 1. If it is added, it classifies contract objects into categories, and it ships with a labelled evaluation set, its accuracy on that set, the cost per thousand contracts, and the original text always shown next to the label.

## 10. Open questions

1. Hosting: an Oracle Cloud Always Free virtual machine (Arm, enough memory for Elasticsearch), as planned for Turno Seguro. It needs an account in your name.
2. Email for alerts: a free tier of a transactional email service, sent from a subdomain of guiazeredo.pt.
3. Name: «Radar de Contratos Públicos» is provisional.
