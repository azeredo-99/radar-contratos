"""Exports a sample of the data for the static demo (docs/demo.md).

The demo runs the web app in the browser only, without the API. This script reads the sample from a
running local stack: the search documents from Elasticsearch and the contract and entity pages from the
API, so the demo shows exactly what the API answers. It writes JSON files to data/demo/ (not tracked).

    python tools/demo/export.py --api http://localhost:5293 --from 2026-10-01
"""

from __future__ import annotations

import argparse
import concurrent.futures as cf
import json
import shutil
import urllib.request
from pathlib import Path

CONTRACT_SHARDS = 128
ENTITY_SHARDS = 256
NAMES_KEPT = 15
DESCRIPTION_CHARS = 160


def get(url: str, body: dict | None = None):
    data = json.dumps(body).encode() if body is not None else None
    request = urllib.request.Request(url, data=data, headers={"Content-Type": "application/json", "Accept": "application/json"})
    with urllib.request.urlopen(request, timeout=120) as response:
        return json.load(response)


def write(path: Path, value) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")


def search_documents(es: str, index: str, signed_from: str) -> list[dict]:
    fields = ["id", "object", "description", "procedure_type", "main_cpv", "cpv_division", "signed_on", "price",
              "municipalities", "districts", "authorities", "awardees", "signals"]
    page = get(f"{es}/{index}/_search?scroll=2m", {
        "size": 5000, "_source": fields, "sort": ["_doc"],
        "query": {"range": {"signed_on": {"gte": signed_from}}},
    })
    docs = []
    while page["hits"]["hits"]:
        docs.extend(hit["_source"] for hit in page["hits"]["hits"])
        page = get(f"{es}/_search/scroll", {"scroll": "2m", "scroll_id": page["_scroll_id"]})
    return docs


def description(doc: dict) -> str | None:
    """The start of the description, which the text search reads; none when it repeats the object."""
    text = (doc.get("description") or "").strip()
    if not text or text == (doc.get("object") or "").strip():
        return None
    return text[:DESCRIPTION_CHARS]


def parties(values) -> list:
    return [[p.get("entity_id"), p.get("name")] for p in values or []]


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--api", default="http://localhost:5080")
    parser.add_argument("--es", default="http://localhost:9200")
    parser.add_argument("--index", default="contracts")
    parser.add_argument("--from", dest="signed_from", default="2026-10-01")
    parser.add_argument("--out", default="data/demo")
    args = parser.parse_args()

    out = Path(args.out)
    if out.exists():
        shutil.rmtree(out)

    docs = search_documents(args.es, args.index, args.signed_from)
    docs.sort(key=lambda d: (d.get("signed_on") or "", d["id"]), reverse=True)
    print(f"{len(docs)} contracts signed from {args.signed_from}")

    # The search rows, one array per contract; web/src/demo/search.ts reads them by position.
    rows = [[
        d["id"], d.get("object"), description(d), d.get("procedure_type"),
        d.get("main_cpv"), d.get("cpv_division"), d.get("signed_on"), d.get("price"), d.get("municipalities") or [],
        d.get("districts") or [], parties(d.get("authorities")), parties(d.get("awardees")), d.get("signals") or [],
    ] for d in docs]
    write(out / "search.json", rows)

    with cf.ThreadPoolExecutor(16) as pool:
        contracts = list(pool.map(lambda d: get(f"{args.api}/api/contracts/{d['id']}"), docs))
    shards: dict[int, dict] = {}
    for contract in contracts:
        # The full published record is three quarters of the size; the page links to it on base.gov.pt.
        contract["published"] = None
        shards.setdefault(contract["id"] % CONTRACT_SHARDS, {})[contract["id"]] = contract
    for shard, values in shards.items():
        write(out / "contracts" / f"{shard}.json", values)
    print(f"{len(contracts)} contract pages")

    entity_ids = sorted({p[0] for row in rows for p in row[10] + row[11] if p[0] is not None})
    with cf.ThreadPoolExecutor(16) as pool:
        entities = list(pool.map(lambda i: get(f"{args.api}/api/entities/{i}"), entity_ids))
    shards = {}
    summaries = []
    for entity in entities:
        names = entity["names"]
        entity["names"] = names[:NAMES_KEPT]
        shards.setdefault(entity["id"] % ENTITY_SHARDS, {})[entity["id"]] = entity
        summaries.append([entity["id"], entity["name"], entity["country"], entity["identifier"],
                          entity["asAuthority"]["contracts"], entity["asAwardee"]["contracts"],
                          [n["name"] for n in names[:5]]])
    for shard, values in shards.items():
        write(out / "entities" / f"{shard}.json", values)
    write(out / "entities.json", summaries)
    print(f"{len(entities)} entity pages")

    status = get(f"{args.api}/api/status")
    status["alerts"] = False
    status["demo"] = {"from": args.signed_from, "to": docs[0].get("signed_on"), "contracts": len(docs),
                      "entities": len(entities)}
    write(out / "status.json", status)
    write(out / "quality.json", get(f"{args.api}/api/quality"))
    write(out / "signals.json", get(f"{args.api}/api/signals"))

    size = sum(f.stat().st_size for f in out.rglob("*") if f.is_file())
    print(f"{size / 1e6:.1f} MB in {out}")


if __name__ == "__main__":
    main()
