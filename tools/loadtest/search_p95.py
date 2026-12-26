"""Measures search latency against a running API (CA-07: p95 under 1 s).

Usage: python tools/loadtest/search_p95.py [base_url] [requests] [concurrency]
Each request is a realistic search: free text, filters or both, with facets, as the web app sends them.
"""
import json
import random
import statistics
import sys
import time
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor

BASE = sys.argv[1] if len(sys.argv) > 1 else "http://localhost:5080"
REQUESTS = int(sys.argv[2]) if len(sys.argv) > 2 else 500
CONCURRENCY = int(sys.argv[3]) if len(sys.argv) > 3 else 8

TEXTS = ["refeições escolares", "limpeza", "manutenção de elevadores", "software", "consultoria",
         "combustível", "medicamentos", "obras de reabilitação", "vigilância", "material de escritório",
         "seguros", "transporte escolar", "iluminação pública", "eventos", "estradas", "papel"]
DISTRICTS = ["Lisboa", "Porto", "Braga", "Coimbra", "Faro", "Aveiro", "Setúbal"]
SORTS = ["relevance", "newest", "priceHigh"]


def query(rng):
    params = {}
    kind = rng.random()
    if kind < 0.6:
        params["q"] = rng.choice(TEXTS)
    if kind > 0.3:
        params["district"] = rng.choice(DISTRICTS)
    if rng.random() < 0.3:
        params["from"] = f"{rng.randint(2015, 2025)}-01-01"
    if rng.random() < 0.2:
        params["cpv"] = rng.choice(["45", "33", "72", "90", "79"])
    if rng.random() < 0.3:
        params["sort"] = rng.choice(SORTS)
    if rng.random() < 0.2:
        params["page"] = str(rng.randint(2, 10))
    return "/api/contracts?" + urllib.parse.urlencode(params)


def timed(path):
    start = time.perf_counter()
    with urllib.request.urlopen(BASE + path, timeout=30) as response:
        body = json.load(response)
    return (time.perf_counter() - start) * 1000, body["total"]


def main():
    rng = random.Random(42)
    paths = [query(rng) for _ in range(REQUESTS)]
    for path in paths[:20]:  # warm-up, not measured
        timed(path)

    started = time.perf_counter()
    with ThreadPoolExecutor(CONCURRENCY) as pool:
        results = list(pool.map(timed, paths))
    elapsed = time.perf_counter() - started

    latencies = sorted(ms for ms, _ in results)
    p = lambda q: latencies[min(len(latencies) - 1, int(q * len(latencies)))]
    print(f"{REQUESTS} searches, {CONCURRENCY} at a time, {REQUESTS / elapsed:.0f} per second")
    print(f"median {statistics.median(latencies):.0f} ms, p95 {p(0.95):.0f} ms, p99 {p(0.99):.0f} ms, max {latencies[-1]:.0f} ms")
    print(f"searches with no results: {sum(1 for _, total in results if total == 0)}")


if __name__ == "__main__":
    main()
