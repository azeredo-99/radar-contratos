// Types and calls for the Radar API (src/Radar.Api). Field names match the JSON it returns.

export interface PartyHit {
  entityId: number | null;
  name: string | null;
}

export interface ContractHit {
  id: number;
  object: string | null;
  procedureType: string | null;
  mainCpv: string | null;
  signedOn: string | null;
  price: number | null;
  municipalities: string[];
  authorities: PartyHit[];
  awardees: PartyHit[];
  highlights: string[];
  signals: SignalCode[];
}

/** The signals (RF-10). Their definitions are on /sinais and in docs/adr/0008-signals.md. */
export type SignalCode = "direct_award_after_limit" | "single_bid";

export interface SignalView {
  code: SignalCode;
  details: {
    article?: number;
    limit?: number;
    priorTotal?: number;
    priorCount?: number;
    fromYear?: number;
    priorContracts?: number[];
    bidders?: number;
  };
}

export interface SignalSummary {
  code: SignalCode;
  evaluated: number;
  flagged: number;
  byYear: { year: number; evaluated: number; flagged: number }[];
}

export interface FacetValue {
  value: string;
  count: number;
}

export type FacetName = "procedureType" | "district" | "cpvDivision" | "year" | "signal";

export interface ContractSearchResult {
  total: number;
  totalValue: number;
  page: number;
  pageSize: number;
  hits: ContractHit[];
  facets: Record<FacetName, FacetValue[]>;
}

export interface PartyView {
  role: "authority" | "awardee";
  name: string | null;
  nif: string | null;
  country: string | null;
  isIndividual: boolean;
  entityId: number | null;
  entityName: string | null;
}

export interface ChangeView {
  runId: number;
  field: string;
  oldValue: unknown;
  newValue: unknown;
}

export interface ContractView {
  id: number;
  object: string | null;
  description: string | null;
  procedureType: string | null;
  contractTypes: string[];
  publishedOn: string | null;
  signedOn: string | null;
  awardDecidedOn: string | null;
  closedOn: string | null;
  price: number | null;
  basePrice: number | null;
  effectivePrice: number | null;
  executionDays: number | null;
  mainCpv: string | null;
  cpvCodes: string[];
  places: string[];
  regime: string | null;
  legalBasis: string | null;
  centralised: boolean | null;
  status: string | null;
  problems: string[];
  missingFromLatestFile: boolean;
  authorities: PartyView[];
  awardees: PartyView[];
  changes: ChangeView[];
  /** Null in the static demo, which leaves the published record out (see the link to base.gov.pt). */
  published: Record<string, unknown> | null;
  sourceUrl: string;
  signals: SignalView[];
}

export interface EntitySummary {
  id: number;
  name: string | null;
  country: string;
  identifier: string;
  authorityContracts: number;
  awardeeContracts: number;
}

export type Role = "authority" | "awardee";

export interface EntityView {
  id: number;
  name: string | null;
  country: string;
  identifier: string;
  nameCount: number;
  names: { name: string; contracts: number; firstSignedOn: string | null; lastSignedOn: string | null }[];
  asAuthority: { contracts: number; value: number };
  asAwardee: { contracts: number; value: number };
  firstSignedOn: string | null;
  lastSignedOn: string | null;
  byYear: { role: Role; year: number; contracts: number; value: number }[];
  byProcedure: { role: Role; procedureType: string | null; contracts: number; value: number }[];
  byCpvDivision: { role: Role; cpvDivision: string | null; contracts: number; value: number }[];
  topAwardees: Counterpart[];
  topAuthorities: Counterpart[];
  signals: { role: Role; signal: SignalCode; contracts: number }[];
}

export interface Counterpart {
  entityId: number;
  name: string | null;
  contracts: number;
  value: number;
}

export interface RunView {
  id: number;
  status: string;
  startedAt: string;
  finishedAt: string | null;
}

export interface StatusView {
  lastRun: RunView | null;
  lastSuccessfulRun: RunView | null;
  contracts: number;
  years: { year: number; contracts: number; loadedAt: string; sourceModifiedAt: string | null; sha1: string }[];
  search: { indexedAt: string; documents: number; indexedRunId: number } | null;
  source: string;
  /** Whether this server sends email alerts. */
  alerts: boolean;
  /** Only in the static demo: the sample it holds. */
  demo?: { from: string; to: string; contracts: number; entities: number };
}

export interface AlertView {
  id: number;
  /** Partly hidden, for example a•••@exemplo.pt. */
  email: string;
  query: string;
  description: string;
  confirmed: boolean;
  createdAt: string;
  confirmedAt: string | null;
}

export interface QualityView {
  definitions: Record<string, string>;
  totals: Record<string, number>;
  years: { year: number; read: number; rejected: number; problems: Record<string, number>; rejections: Record<string, number> }[];
}

/** An error the API answered with. `errors` holds the field messages of a 400. */
export class ApiError extends Error {
  readonly status: number;
  readonly errors: Record<string, string[]>;

  constructor(status: number, message: string, errors: Record<string, string[]> = {}) {
    super(message);
    this.status = status;
    this.errors = errors;
  }
}

/** True in the static demo (docs/demo.md), which answers from JSON files instead of the API. */
export const isDemo = import.meta.env.VITE_DEMO === "1";

export function getJson<T>(path: string, signal?: AbortSignal): Promise<T> {
  if (isDemo) return import("./demo/api").then((demo) => demo.demoGet<T>(path));
  return request<T>(path, { signal, headers: { Accept: "application/json" } });
}

/** POSTs JSON. Answers without a body (202 or 204) resolve to undefined. */
export function postJson<T>(path: string, body: unknown): Promise<T> {
  if (isDemo) return import("./demo/api").then((demo) => demo.demoPost());
  return request<T>(path, {
    method: "POST",
    headers: { Accept: "application/json", "Content-Type": "application/json" },
    body: JSON.stringify(body),
  });
}

async function request<T>(path: string, init: RequestInit): Promise<T> {
  let response: Response;
  try {
    response = await fetch(path, init);
  } catch (error) {
    if ((error as Error).name === "AbortError") throw error;
    throw new ApiError(0, "Não foi possível contactar o servidor.");
  }

  if (response.ok) {
    const text = await response.text();
    return (text ? JSON.parse(text) : undefined) as T;
  }

  let problem: { title?: string; detail?: string; errors?: Record<string, string[]> } = {};
  try {
    problem = await response.json();
  } catch {
    // Not every error has a body.
  }

  const message =
    response.status === 404 ? "Não encontrado." :
    response.status === 429 ? "Demasiados pedidos seguidos. Tente de novo dentro de um minuto." :
    response.status === 503 ? "A pesquisa está temporariamente indisponível." :
    problem.detail ?? problem.title ?? `O servidor respondeu ${response.status}.`;
  throw new ApiError(response.status, message, problem.errors ?? {});
}

/** The search parameters the API understands. The web app's URL uses the same names. */
export const searchParameterNames = [
  "q", "cpv", "district", "municipality", "procedure", "minPrice", "maxPrice",
  "from", "to", "authority", "awardee", "signal", "sort", "page", "pageSize",
] as const;

export type SearchParameter = (typeof searchParameterNames)[number];

/** The parameters that choose which contracts match; an alert saves only these. */
export const filterParameterNames: readonly SearchParameter[] = searchParameterNames.filter(
  (name) => name !== "sort" && name !== "page" && name !== "pageSize",
);

/** The filters of a search, in the fixed order, or "" when there are none. */
export function filterQuery(params: URLSearchParams): string {
  const out = new URLSearchParams();
  for (const name of filterParameterNames) {
    const value = params.get(name)?.trim();
    if (value) out.set(name, value);
  }
  return out.toString();
}

/** Keeps only the known, non-empty parameters, in a fixed order, so equal searches give equal URLs. */
export function searchQuery(params: URLSearchParams): string {
  const out = new URLSearchParams();
  for (const name of searchParameterNames) {
    const value = params.get(name)?.trim();
    if (value) out.set(name, value);
  }
  return out.toString();
}
