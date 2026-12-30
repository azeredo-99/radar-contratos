// The contract search of the static demo (docs/demo.md), run in the browser over the sample that
// tools/demo/export.py writes. It follows src/Radar.Search/ContractSearch.cs: the same filters,
// facets, sorts and page size, with a simpler text match (every word, as a word or word start).

import type { ContractHit, ContractSearchResult, FacetName, FacetValue, PartyHit, SignalCode } from "../api";

/** One row of search.json, by position. */
export type SearchRow = [
  id: number,
  object: string | null,
  description: string | null,
  procedureType: string | null,
  mainCpv: string | null,
  cpvDivision: string | null,
  signedOn: string | null,
  price: number | null,
  municipalities: string[],
  districts: string[],
  authorities: [number | null, string | null][],
  awardees: [number | null, string | null][],
  signals: SignalCode[],
];

interface Doc {
  row: SearchRow;
  object: string;
  description: string;
  names: string;
}

const facetSizes: [FacetName, number][] = [
  ["procedureType", 15],
  ["district", 30],
  ["cpvDivision", 50],
  ["year", 30],
  ["signal", 10],
];

export function fold(text: string): string {
  return text.normalize("NFD").replace(/\p{M}/gu, "").toLowerCase();
}

function words(text: string): string[] {
  return fold(text).split(/[^\p{L}\p{N}]+/u).filter(Boolean);
}

export function prepare(rows: SearchRow[]): Doc[] {
  return rows.map((row) => ({
    row,
    object: fold(row[1] ?? ""),
    description: fold(row[2] ?? ""),
    names: fold([...row[10], ...row[11]].map((p) => p[1] ?? "").join(" | ")),
  }));
}

function wordStart(token: string): RegExp {
  return new RegExp(`(^|[^\\p{L}\\p{N}])${token.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}`, "u");
}

/** Marks the words that start with one of the tokens, as the API's highlights do. */
function mark(text: string | null, tokens: string[]): string | null {
  if (!text) return null;
  let marked = false;
  const out = text.replace(/[\p{L}\p{N}]+/gu, (word) => {
    const folded = fold(word);
    if (tokens.some((t) => folded.startsWith(t))) {
      marked = true;
      return `<mark>${word}</mark>`;
    }
    return word;
  });
  return marked ? out : null;
}

function number(value: string | null): number | null {
  if (value === null || value.trim() === "") return null;
  const n = Number(value);
  return Number.isFinite(n) ? n : null;
}

const party = ([entityId, name]: [number | null, string | null]): PartyHit => ({ entityId, name });

export function search(docs: Doc[], params: URLSearchParams): ContractSearchResult {
  const get = (name: string) => params.get(name)?.trim() || null;
  const text = get("q");
  const tokens = text ? words(text) : [];
  const patterns = tokens.map(wordStart);
  const cpv = get("cpv");
  const district = get("district");
  const municipality = get("municipality");
  const procedure = get("procedure");
  const authority = number(get("authority"));
  const awardee = number(get("awardee"));
  const signal = get("signal");
  const minPrice = number(get("minPrice"));
  const maxPrice = number(get("maxPrice"));
  const from = get("from");
  const to = get("to");

  const matches: { doc: Doc; score: number }[] = [];
  for (const doc of docs) {
    const r = doc.row;
    if (cpv && !(r[4] ?? "").startsWith(cpv)) continue;
    if (district && !r[9].includes(district)) continue;
    if (municipality && !r[8].includes(municipality)) continue;
    if (procedure && r[3] !== procedure) continue;
    if (authority !== null && !r[10].some((p) => p[0] === authority)) continue;
    if (awardee !== null && !r[11].some((p) => p[0] === awardee)) continue;
    if (signal && !r[12].includes(signal as SignalCode)) continue;
    if (minPrice !== null && (r[7] === null || r[7] < minPrice)) continue;
    if (maxPrice !== null && (r[7] === null || r[7] > maxPrice)) continue;
    if (from && (r[6] === null || r[6] < from)) continue;
    if (to && (r[6] === null || r[6] > to)) continue;

    let score = 0;
    let all = true;
    for (const pattern of patterns) {
      const s = (pattern.test(doc.object) ? 3 : 0) + (pattern.test(doc.names) ? 2 : 0) + (pattern.test(doc.description) ? 1 : 0);
      if (s === 0) {
        all = false;
        break;
      }
      score += s;
    }
    if (all) matches.push({ doc, score });
  }

  const sort = (get("sort") ?? (tokens.length ? "relevance" : "newest")).toLowerCase();
  const date = (m: { doc: Doc }) => m.doc.row[6] ?? "";
  const byDate = (a: { doc: Doc }, b: { doc: Doc }, dir: number) => {
    if (date(a) !== date(b)) return !date(a) ? 1 : !date(b) ? -1 : date(a) < date(b) ? -dir : dir;
    return (a.doc.row[0] - b.doc.row[0]) * dir;
  };
  const byPrice = (a: { doc: Doc }, b: { doc: Doc }, dir: number) => {
    const pa = a.doc.row[7], pb = b.doc.row[7];
    if (pa !== pb) return pa === null ? 1 : pb === null ? -1 : (pa - pb) * dir;
    return (a.doc.row[0] - b.doc.row[0]) * dir;
  };
  matches.sort((a, b) =>
    sort === "relevance" ? b.score - a.score || byDate(a, b, -1)
    : sort === "oldest" ? byDate(a, b, 1)
    : sort === "pricehigh" ? byPrice(a, b, -1)
    : sort === "pricelow" ? byPrice(a, b, 1)
    : byDate(a, b, -1));

  const counts: Record<FacetName, Map<string, number>> = {
    procedureType: new Map(), district: new Map(), cpvDivision: new Map(), year: new Map(), signal: new Map(),
  };
  const add = (facet: FacetName, value: string | null) => {
    if (value) counts[facet].set(value, (counts[facet].get(value) ?? 0) + 1);
  };
  let totalValue = 0;
  for (const { doc: { row } } of matches) {
    add("procedureType", row[3]);
    row[9].forEach((d) => add("district", d));
    add("cpvDivision", row[5]);
    add("year", row[6]?.slice(0, 4) ?? null);
    row[12].forEach((s) => add("signal", s));
    totalValue += row[7] ?? 0;
  }
  const facets = Object.fromEntries(facetSizes.map(([name, size]) => [name,
    [...counts[name]].sort((a, b) => b[1] - a[1] || (a[0] < b[0] ? -1 : 1)).slice(0, size)
      .map(([value, count]): FacetValue => ({ value, count }))])) as Record<FacetName, FacetValue[]>;

  const page = Math.max(1, Math.trunc(number(get("page")) ?? 1));
  const pageSize = Math.min(100, Math.max(1, Math.trunc(number(get("pageSize")) ?? 20)));
  const hits: ContractHit[] = matches.slice((page - 1) * pageSize, page * pageSize).map(({ doc: { row } }) => ({
    id: row[0],
    object: row[1],
    procedureType: row[3],
    mainCpv: row[4],
    signedOn: row[6],
    price: row[7],
    municipalities: row[8],
    authorities: row[10].map(party),
    awardees: row[11].map(party),
    highlights: tokens.length ? [mark(row[1], tokens), mark(row[2], tokens)].filter((h): h is string => h !== null) : [],
    signals: row[12],
  }));

  return { total: matches.length, totalValue: Math.round(totalValue * 100) / 100, page, pageSize, hits, facets };
}
