# Static demo

The public demo at [guiazeredo.pt/radar](https://guiazeredo.pt/radar) is the same web app, built to run in
the browser with no API, database or search server. It exists because the full stack needs a server with
about 8 GB of memory and 60 GB of disk (see [deploy.md](deploy.md)), and the project has no hosting yet.

## What it holds

- **Contract search and contract pages:** only the sample, the contracts signed from 1 October 2026 to the
  last date in the data (37,310 contracts when it was built on 30 December 2026).
- **Entity pages:** the API's answer for every entity in the sample, so the totals, years and counterparts
  cover all 2.3 million contracts. The list of spellings is cut to the 15 most used.
- **Signals, data quality and the data date:** the API's answers, for the whole data set.
- **Not included:** email alerts (the form is hidden and the API calls answer 503), and the full published
  record on the contract page, which is three quarters of the size; the page still links to base.gov.pt.

Every page shows a notice saying this.

## How it works

`tools/demo/export.py` reads a running local stack: the search documents from Elasticsearch and the
contract and entity pages from the API, so the demo shows exactly what the API answers. It writes JSON to
`data/demo/` (not tracked): `search.json` with one array per contract, contract and entity pages split
into 128 and 256 files by id, and the status, quality and signal answers.

In the demo build (`VITE_DEMO=1`, from `web/.env.demo`) `getJson` sends each API path to
`web/src/demo/api.ts`, which answers from those files. `web/src/demo/search.ts` runs the contract search:
the same filters, facets, sorts and page size as `ContractSearch.cs`, with a simpler text match (every
word must start a word in the object, description or party names; object matches weigh most). The router
uses the URL hash, because a folder of static files cannot answer every path.

## Building it

```
docker compose up -d postgres elasticsearch
dotnet run --project src/Radar.Api                  # note the port it listens on
python tools/demo/export.py --api http://localhost:<port> --from 2026-10-01
cd web && npm run build:demo                          # web/dist-demo, served under /radar/
```

The site repository copies `web/dist-demo` to `public/radar`. About 110 MB of JSON, 19 MB compressed;
a visitor downloads the search file (3.4 MB compressed) and one file per contract or entity page opened.
