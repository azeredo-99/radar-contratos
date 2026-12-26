# Radar de Contratos Públicos

Search and follow Portuguese public contracts, built on the open data that IMPIC publishes every week from the Portal BASE.

**Status:** the ingestion works: it loads every yearly file into PostgreSQL, keeps it up to date each week, and groups contracts by authority and company through their NIF. Search, the API and the web app come next.

## Documents

- [Data profile](docs/data-profile.md): what the source files contain, measured on the 2012 and 2026 files.
- [Specification](docs/specification.md): scope, requirements and acceptance criteria.
- Architecture decisions: [stack](docs/adr/0001-stack.md), [weekly ingestion](docs/adr/0002-weekly-ingestion.md), [entities by NIF](docs/adr/0003-entities-by-nif.md), [awardees without a NIF and individuals](docs/adr/0004-awardees-without-nif-and-individuals.md), [SQL migrations and bulk merge](docs/adr/0005-sql-migrations-and-bulk-merge.md).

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

Problems found: 240,927 awardee entries without a NIF, 6,824 zero prices, 2,063 contracts without an awardee, 215 negative prices.

## Tests

```
dotnet test
```

Unit tests cover NIF validation, parsing, the dataset catalogue, downloads and the schedule. Integration tests run the loader against PostgreSQL 18 in Docker (Testcontainers), including the acceptance criteria: loading a file twice changes nothing, a cancelled load leaves the data as it was, and a changed price is recorded with both values.

## Reproducing the data profile

Python 3.12 or later, no extra packages. Download a yearly ZIP from the dataset page on dados.gov.pt, then:

```
python tools/profile/profile_year.py Contratos2026.zip profile2026.json
python tools/profile/missing_nifs.py Contratos2026.zip tools/profile
```

## Data source

«Contratos Públicos - Portal Base - IMPIC», dados.gov.pt, declared by the publisher as public domain. This project is not affiliated with IMPIC.
