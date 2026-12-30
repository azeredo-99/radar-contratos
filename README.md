# Radar de Contratos Públicos

Search and follow Portuguese public contracts, built on the open data that IMPIC publishes every week from the Portal BASE.

**Status:** the ingestion loads every yearly file into PostgreSQL, keeps it up to date each week, and groups contracts by authority and company through their NIF. The contracts are searchable through Elasticsearch, an HTTP API and a web app in Portuguese, any search can be followed by email, and two signals mark contracts that deserve a second look, each with a written definition.

**Demo:** [guiazeredo.pt/radar](https://guiazeredo.pt/radar), the web app running in the browser on a sample of 37,310 contracts (signed 1 October to 19 December 2026), with no server. See [docs/demo.md](docs/demo.md).

## Documents

- [Data profile](docs/data-profile.md): what the source files contain, measured on the 2012 and 2026 files.
- [Specification](docs/specification.md): scope, requirements and acceptance criteria.
- Deploying: [docs/deploy.md](docs/deploy.md), one server with Docker Compose and Caddy.
- Architecture decisions: [stack](docs/adr/0001-stack.md), [weekly ingestion](docs/adr/0002-weekly-ingestion.md), [entities by NIF](docs/adr/0003-entities-by-nif.md), [awardees without a NIF and individuals](docs/adr/0004-awardees-without-nif-and-individuals.md), [SQL migrations and bulk merge](docs/adr/0005-sql-migrations-and-bulk-merge.md), [search index](docs/adr/0006-search-index.md), [email alerts](docs/adr/0007-email-alerts.md), [signals](docs/adr/0008-signals.md).

## Running the ingestion

Requires the .NET 10 SDK and Docker.

```
docker compose up -d
cd src/Radar.Worker
dotnet run -- ingest                     # every year whose file changed since the last load
dotnet run -- ingest --year 2026 --force # one year, even if it has not changed
dotnet run                               # stay running and load every Monday at 04:00, Lisbon time
```

After each run that loaded something, the worker rebuilds the entities: one per NIF (or foreign identifier), with every spelling of its name, a display name and its totals. `dotnet run -- entities` rebuilds them on demand.

Each run reads the dataset API, downloads only the files whose SHA-1 changed, and loads each year in one transaction. What happened is recorded in `ingestion_runs` and `ingestion_run_files`; changed fields of each contract are in `contract_changes`.

### Measured on the full data set

First load of all fifteen files, on a desktop PC with PostgreSQL 18 in Docker (26 December 2026):

| | |
|---|---|
| Contracts loaded | 2,318,805, none rejected |
| Time, including downloads | 17 min 35 s (target: under 30 min) |
| Peak memory of the worker | 110 MB (target: under 1 GB) |
| Database size | 7.0 GB |
| Second run, nothing changed | 3.6 s, every year skipped by checksum |
| 2012 reloaded with `--force` | 17 s, 64,783 unchanged, table identical |
| Entities built | 104,185, with 381,623 spellings of their names |
| First entity build | 4 min 40 s (links 4.4 million parties) |
| Weekly entity rebuild | 59 s |

| Search index, full rebuild | 2,318,805 contracts in 165 s, 922 MB |
| Search latency, 8 concurrent clients | median 47 ms, p95 145 ms (target: p95 under 1 s) |

Problems found: 240,927 awardee entries without a NIF, 6,824 zero prices, 2,063 contracts without an awardee, 215 negative prices.

## Search and the API

After each ingestion the worker sends the contracts that changed to Elasticsearch. `dotnet run -- index` does the same on demand, and `dotnet run -- reindex` builds a new index from every contract and switches to it ([ADR-0006](docs/adr/0006-search-index.md)).

```
cd src/Radar.Api
dotnet run --urls http://localhost:5080
```

| Endpoint | |
|---|---|
| `GET /api/contracts` | Search: `q` (words, accents optional), `cpv` (a code or a prefix such as `45`), `district`, `municipality`, `procedure`, `minPrice`, `maxPrice`, `from`, `to`, `authority`, `awardee` (entity ids), `signal`, `sort` (`relevance`, `newest`, `oldest`, `priceHigh`, `priceLow`), `page`, `pageSize` (up to 50). Returns the total, the summed value, highlights, and counts by procedure, district, CPV division, year and signal. |
| `GET /api/contracts/{id}` | One contract: fields, parties, the fields changed between versions, the record as published and the link to the Portal BASE. |
| `GET /api/entities?q=` | Authorities and companies by any spelling of their name, or by NIF. |
| `GET /api/entities/{id}` | Spellings, totals by year and procedure, and the ten entities it deals with most. |
| `GET /api/signals` | Each signal with how many contracts it looked at and flagged, by year. |
| `GET /api/status` | When the data was last loaded and indexed, per yearly file. |
| `GET /api/quality` | The data-quality problems in each yearly file, and what each one means. |
| `POST /api/alerts` | Asks for an alert: `{ "email", "query" }`, where `query` holds the search's filters. Sends a confirmation email; at most 10 requests an hour per client. |
| `POST /api/alerts/confirm`, `/manage`, `/cancel` | `{ "token" }` from the links in the emails: confirm, show, or cancel and delete the address. |
| `POST /api/alerts/unsubscribe?token=` | One-click unsubscribe from a mail app (RFC 8058). |
| `GET /openapi/v1.json`, `GET /health` | The OpenAPI document, and a health check of PostgreSQL and Elasticsearch. |

Individuals never appear in search or among entities. On a contract page their name is shown as published, without their tax number ([ADR-0004](docs/adr/0004-awardees-without-nif-and-individuals.md)). Each client is limited to 120 requests a minute.

## Email alerts

Any search with at least one word or filter can be followed by email. After each weekly run, once the run is indexed, each confirmed alert gets one email with the contracts first loaded since its previous email that match its search, newest first, up to 30, with a link to the rest. When nothing new matches, no email is sent. There are no accounts: an alert starts when its confirmation link is opened, and the link at the end of each email cancels it and deletes the address ([ADR-0007](docs/adr/0007-email-alerts.md)).

`dotnet run -- alerts` sends the alerts for the latest indexed run. Running it again sends nothing: each alert gets at most one email per run (RF-09).

In development the emails go to Mailpit (`docker compose up -d`), which keeps them at http://localhost:8025 and sends none. On a server, the API and the worker need the same settings:

```
Alerts__SigningKey=<random, 32 characters or more>
Alerts__PublicUrl=https://<web app>
Alerts__ApiUrl=https://<API>
Alerts__FromAddress=alertas@<domain>
Alerts__SmtpHost=<SMTP server>  Alerts__SmtpPort=587  Alerts__SmtpUser=...  Alerts__SmtpPassword=...
```

Without a signing key alerts are off: the endpoints are not mapped, `/api/status` says `"alerts": false`, and the web app doesn't offer them.

## Signals

After the entities, each run computes two signals (RF-10, [ADR-0008](docs/adr/0008-signals.md)):

- **Ajuste direto após o limite acumulado**: a value-based direct award to a company that had already been awarded, by the same authority and the same kind of direct award, contracts totalling the limit of art. 113.º, n.º 2, of the CCP (20 000 € for goods and services, 30 000 € for works) in that year and the two before. Evaluated for contracts signed from 2018 to 30 September 2026.
- **Concurso público com um só concorrente**: a public tender whose published list of bidders has one name.

A signal is not evidence of wrongdoing. Each has a page in the web app (`/sinais`) with its rule, its threshold and its source, and what it can't see. `dotnet run -- signals` recomputes them; run `reindex` afterwards to update the search.

## The web app

React and TypeScript, built with Vite, in `web/`. Requires Node 22. With the API running on port 5080:

```
cd web
npm install
npm run dev          # http://localhost:5173, forwards /api to the API
npm test
npm run build        # static files in web/dist
```

Pages: contract search with filters and counts (`/`), a contract (`/contratos/{id}`), entity search (`/entidades`), an entity with its totals by year, procedure and CPV, its main counterparts and every spelling of its name (`/entidades/{id}`), the signals and their definitions (`/sinais`), data quality (`/qualidade`), the method (`/sobre`), and the pages the alert emails link to (`/alertas/confirmar`, `/alertas/gerir`). Every search is in the URL, with the same parameter names as the API, so it can be shared. Every page shows the date of the last successful load (RF-08).

The design is a reference tool rather than a product page: paper-coloured surface, Source Serif 4 for headings and IBM Plex Sans for text, both self-hosted, hairline rules instead of cards, and one blue for links and chart marks. Every text colour reaches 4.5:1 contrast in light and dark mode. Charts have a tooltip and a table view with the exact values.

`npm run build:demo` builds the static demo instead (see [docs/demo.md](docs/demo.md)).

To measure search latency against a running API: `python tools/loadtest/search_p95.py http://localhost:5080 1000 8`.

## Tests

```
dotnet test
```

Unit tests cover NIF validation, parsing, text cleaning (real broken cases from the files: Windows-1252 dashes read as Latin-1, names encoded once and twice, correct accented text left alone), the dataset catalogue, downloads and the schedule. Integration tests run the loader against PostgreSQL 18 in Docker (Testcontainers), including the acceptance criteria: loading a file twice changes nothing, a cancelled load leaves the data as it was, a changed price is recorded with both values, and a newer parser re-reads stored contracts without recording a change.

The web tests (Vitest and Testing Library) render the pages against a mocked API: the search URL sent to the API, filters, errors in Portuguese, an individual shown without a link or a tax number, every year in an entity's chart, and highlights rendered as text, never as HTML.

The signal tests load contracts as the publisher shapes them and check each rule's edges: the limit reached exactly, works counted apart from goods and services, the three economic years, material criteria and prior consultations left out, awards decided the same day or after the 2026 revision not counted, individuals never evaluated, tenders without a list of bidders not counted, and contracts whose signals change sent to the index.

The alert tests load real runs one after another and check CA-08: an email lists exactly the contracts that are new and match, a corrected old contract is not listed, a run never sends an alert twice, a failed send is caught up by the next email, unconfirmed alerts get nothing and are deleted after a week, links are encoded, and names from the data are escaped in the HTML. Through the API: confirmation works once, a forged cancel link is refused, asking twice sends one email and gives the same answer, and asking for alerts has its own rate limit.

The API tests start PostgreSQL and Elasticsearch in Docker, load sample contracts through the real ingestion, index them and call the API over HTTP: text search with and without accents, filters, sorting, paging, facets, validation, the rate limit, and the rule that a person's name never finds anything (CA-06).

## Reproducing the data profile

Python 3.12 or later, no extra packages. Download a yearly ZIP from the dataset page on dados.gov.pt, then:

```
python tools/profile/profile_year.py Contratos2026.zip profile2026.json
python tools/profile/missing_nifs.py Contratos2026.zip tools/profile
```

## Data source

«Contratos Públicos - Portal Base - IMPIC», dados.gov.pt, declared by the publisher as public domain. This project is not affiliated with IMPIC.
