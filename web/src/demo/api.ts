// The API of the static demo (docs/demo.md): answers the same paths as src/Radar.Api from the JSON
// files that tools/demo/export.py writes, so the pages work unchanged with no server.

import { ApiError, type ContractView, type EntitySummary, type EntityView } from "../api";
import { fold, prepare, search, type SearchRow } from "./search";

const CONTRACT_SHARDS = 128;
const ENTITY_SHARDS = 256;
const base = `${import.meta.env.BASE_URL}demo-data/`;

const files = new Map<string, Promise<unknown>>();

function load<T>(name: string): Promise<T> {
  let file = files.get(name);
  if (!file) {
    file = fetch(base + name).then((response) => {
      if (!response.ok) throw new ApiError(response.status, "Não foi possível carregar os dados da demonstração.");
      return response.json();
    });
    file.catch(() => files.delete(name));
    files.set(name, file);
  }
  return file as Promise<T>;
}

let docs: Promise<ReturnType<typeof prepare>> | undefined;
const searchDocs = () => (docs ??= load<SearchRow[]>("search.json").then(prepare));

type Summary = [number, string | null, string, string, number, number, string[]];
let entityList: Promise<{ summary: EntitySummary; names: string[] }[]> | undefined;
const entities = () => (entityList ??= load<Summary[]>("entities.json").then((rows) => rows.map((r) => ({
  summary: { id: r[0], name: r[1], country: r[2], identifier: r[3], authorityContracts: r[4], awardeeContracts: r[5] },
  names: r[6].map(fold),
}))));

const notFound = () => new ApiError(404, "Não encontrado. A demonstração tem só uma amostra dos contratos.");

async function byId<T>(folder: string, shards: number, id: number): Promise<T> {
  const shard = await load<Record<string, T>>(`${folder}/${id % shards}.json`);
  const value = shard[id];
  if (!value) throw notFound();
  return value;
}

export async function demoGet<T>(path: string): Promise<T> {
  const url = new URL(path, "http://demo");
  const route = url.pathname;
  let match: RegExpMatchArray | null;

  if (route === "/api/status") return load<T>("status.json");
  if (route === "/api/quality") return load<T>("quality.json");
  if (route === "/api/signals") return load<T>("signals.json");
  if (route === "/api/contracts") return search(await searchDocs(), url.searchParams) as T;
  if ((match = route.match(/^\/api\/contracts\/(\d+)$/))) return byId<ContractView>("contracts", CONTRACT_SHARDS, Number(match[1])) as Promise<T>;
  if ((match = route.match(/^\/api\/entities\/(\d+)$/))) return byId<EntityView>("entities", ENTITY_SHARDS, Number(match[1])) as Promise<T>;
  if (route === "/api/entities") {
    const text = url.searchParams.get("q")?.trim() ?? "";
    const limit = Math.min(50, Math.max(1, Number(url.searchParams.get("limit")) || 20));
    // As the API: the words in the order typed, with anything between them, or the exact NIF.
    const parts = fold(text).split(" ").filter(Boolean).map((w) => w.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"));
    const pattern = new RegExp(parts.join(".*"));
    return (await entities())
      .filter((e) => e.summary.identifier === text || e.names.some((n) => pattern.test(n)))
      .sort((a, b) => (b.summary.authorityContracts + b.summary.awardeeContracts) - (a.summary.authorityContracts + a.summary.awardeeContracts) || a.summary.id - b.summary.id)
      .slice(0, limit)
      .map((e) => e.summary) as T;
  }
  throw notFound();
}

export function demoPost(): never {
  throw new ApiError(503, "Os alertas por email não estão disponíveis na demonstração.");
}
