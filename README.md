# Radar de Contratos Públicos

Search and follow Portuguese public contracts, built on the open data that IMPIC publishes every week from the Portal BASE.

**Status:** phase 0 — data profiling and specification. No application code yet.

## Documents

- [Data profile](docs/data-profile.md): what the source files contain, measured on the 2012 and 2026 files.
- [Specification](docs/specification.md): scope, requirements and acceptance criteria.
- Architecture decisions: [stack](docs/adr/0001-stack.md), [weekly ingestion](docs/adr/0002-weekly-ingestion.md), [entities by NIF](docs/adr/0003-entities-by-nif.md), [awardees without a NIF and individuals](docs/adr/0004-awardees-without-nif-and-individuals.md).

## Reproducing the data profile

Python 3.12 or later, no extra packages. Download a yearly ZIP from the dataset page on dados.gov.pt, then:

```
python tools/profile/profile_year.py Contratos2026.zip profile2026.json
python tools/profile/missing_nifs.py Contratos2026.zip tools/profile
```

## Data source

«Contratos Públicos - Portal Base - IMPIC», dados.gov.pt, declared by the publisher as public domain. This project is not affiliated with IMPIC.
