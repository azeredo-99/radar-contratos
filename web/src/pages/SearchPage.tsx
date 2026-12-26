import { useEffect, useState, type FormEvent, type ReactNode } from "react";
import { Link, useSearchParams } from "react-router";
import { filterQuery, searchQuery, type ContractHit, type ContractSearchResult, type FacetValue } from "../api";
import { formatCount, formatEuros, formatEurosShort, formatShortDate, highlightParts, plural } from "../format";
import { cpvDivisionName, signalHref, signalNames, sortNames } from "../labels";
import { AlertForm } from "../components/AlertForm";
import { useStatus } from "../components/Layout";
import { ErrorState, Loading, useTitle } from "../components/States";
import { useApi } from "../useApi";

const pageSize = 20;
const maxResultWindow = 10_000;

/** The contract search. Everything lives in the URL, with the API's own parameter names. */
export function SearchPage() {
  const [params, setParams] = useSearchParams();
  const query = searchQuery(params);
  const result = useApi<ContractSearchResult>(`/api/contracts?${query}`);
  const text = params.get("q") ?? "";
  useTitle(text ? `«${text}»` : undefined);

  // Changing any filter goes back to the first page.
  const update = (changes: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [name, value] of Object.entries(changes)) {
      if (value === null || value === "") next.delete(name);
      else next.set(name, value);
    }
    if (!("page" in changes)) next.delete("page");
    setParams(next);
  };

  return (
    <>
      <div className="search-intro">
        <h1>Contratos públicos</h1>
        <p>
          Todos os contratos publicados no Portal BASE desde 2012. Pesquise pelo objeto do contrato, pela entidade
          adjudicante ou pela empresa, com ou sem acentos.
        </p>
        <SearchBox initial={text} onSearch={(q) => update({ q, sort: null })} />
        <ActiveFilters params={params} update={update} />
      </div>

      <div className="search-layout">
        <Filters params={params} update={update} result={result.data} />
        <section aria-labelledby="resultados" aria-busy={result.state === "loading"}>
          <h2 id="resultados" className="visually-hidden">Resultados</h2>
          {result.state === "error" ? (
            <SearchError error={result.error} retry={result.retry} />
          ) : !result.data ? (
            <Loading label="A pesquisar…" />
          ) : (
            <Results result={result.data} loading={result.state === "loading"} params={params} update={update} />
          )}
        </section>
      </div>
    </>
  );
}

function SearchBox({ initial, onSearch }: { initial: string; onSearch: (q: string) => void }) {
  const [value, setValue] = useState(initial);
  useEffect(() => setValue(initial), [initial]);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    onSearch(value.trim());
  };

  return (
    <form role="search" className="search-bar" onSubmit={submit}>
      <label htmlFor="q" className="visually-hidden">Pesquisar contratos</label>
      <input id="q" type="search" value={value} onChange={(e) => setValue(e.target.value)}
        placeholder="Ex.: refeições escolares, limpeza, Município de Braga" autoComplete="off" />
      <button type="submit" className="button">Pesquisar</button>
    </form>
  );
}

const filterNames: Record<string, string> = {
  district: "Distrito", municipality: "Concelho", procedure: "Procedimento", cpv: "CPV",
  minPrice: "Preço mínimo", maxPrice: "Preço máximo", from: "Desde", to: "Até",
  authority: "Entidade adjudicante", awardee: "Adjudicatário", signal: "Sinal",
};

function filterValue(name: string, value: string): string {
  if (name === "cpv") return value.length === 2 ? `${value} · ${cpvDivisionName(value)}` : value;
  if (name === "minPrice" || name === "maxPrice") return formatEuros(Number(value));
  if (name === "from" || name === "to") return formatShortDate(value);
  if (name === "authority" || name === "awardee") return `n.º ${value}`;
  if (name === "signal") return signalNames[value] ?? value;
  return value;
}

function ActiveFilters({ params, update }: { params: URLSearchParams; update: (c: Record<string, string | null>) => void }) {
  const active = Object.keys(filterNames).filter((name) => params.get(name));
  if (active.length === 0) return null;
  return (
    <ul className="active-filters" aria-label="Filtros ativos">
      {active.map((name) => (
        <li key={name} className="chip">
          <span><span className="secondary">{filterNames[name]}:</span> {filterValue(name, params.get(name) ?? "")}</span>
          <button type="button" onClick={() => update({ [name]: null })} aria-label={`Remover filtro ${filterNames[name]}`}>×</button>
        </li>
      ))}
      {active.length > 1 && (
        <li><button type="button" className="link-button small" onClick={() => update(Object.fromEntries(active.map((n) => [n, null])))}>Limpar filtros</button></li>
      )}
    </ul>
  );
}

function Filters({ params, update, result }: {
  params: URLSearchParams; update: (c: Record<string, string | null>) => void; result?: ContractSearchResult;
}) {
  const facets = result?.facets;
  // On narrow screens the filters are folded away behind a button, so the results come first.
  const [open, setOpen] = useState(false);
  const year = params.get("from")?.slice(0, 4) === params.get("to")?.slice(0, 4) ? params.get("from")?.slice(0, 4) : undefined;

  return (
    <aside className="filters-column" aria-label="Filtros">
      <button type="button" className="button button-quiet filters-button" aria-expanded={open} aria-controls="filters" onClick={() => setOpen(!open)}>
        {open ? "Esconder filtros" : "Filtros"}
      </button>
      <div id="filters" className={open ? "filters is-open" : "filters"}>
      <Facet title="Distrito" values={facets?.district} selected={params.get("district")}
        onSelect={(v) => update({ district: v })} />
      <Facet title="Área (CPV)" values={facets?.cpvDivision} selected={params.get("cpv")?.slice(0, 2) ?? null}
        label={(v) => cpvDivisionName(v)} onSelect={(v) => update({ cpv: v })} limit={8} />
      <Facet title="Procedimento" values={facets?.procedureType} selected={params.get("procedure")}
        onSelect={(v) => update({ procedure: v })} limit={6} />
      <Facet title="Ano de celebração" values={facets?.year && [...facets.year].sort((a, b) => b.value.localeCompare(a.value))}
        selected={year ?? null} onSelect={(v) => update(v ? { from: `${v}-01-01`, to: `${v}-12-31` } : { from: null, to: null })} limit={8} />
      <Facet title="Sinais" values={facets?.signal} selected={params.get("signal")}
        label={(v) => signalNames[v] ?? v} onSelect={(v) => update({ signal: v })}
        note={<Link to="/sinais">O que são os sinais</Link>} />
      <RangeFilter title="Preço (€)" type="number" names={["minPrice", "maxPrice"]} labels={["Mínimo", "Máximo"]} params={params} update={update} />
      <RangeFilter title="Data de celebração" type="date" names={["from", "to"]} labels={["Desde", "Até"]} params={params} update={update} />
      </div>
    </aside>
  );
}

function Facet({ title, values, selected, onSelect, label = (v) => v, limit = 10, note }: {
  title: string; values?: FacetValue[]; selected: string | null; onSelect: (value: string | null) => void;
  label?: (value: string) => string; limit?: number; note?: ReactNode;
}) {
  const [expanded, setExpanded] = useState(false);
  if (!values || values.length === 0) return null;
  const shown = expanded ? values : values.slice(0, limit);
  return (
    <div className="filter-group">
      <h3>{title}</h3>
      <ul className="facet-list">
        {shown.map((v) => {
          const isSelected = selected === v.value;
          return (
            <li key={v.value}>
              <button type="button" aria-pressed={isSelected} onClick={() => onSelect(isSelected ? null : v.value)}>
                <span>{label(v.value)}</span>
                <span className="count">{formatCount(v.count)}</span>
              </button>
            </li>
          );
        })}
      </ul>
      {values.length > limit && (
        <button type="button" className="link-button small" onClick={() => setExpanded(!expanded)}>
          {expanded ? "Mostrar menos" : `Mostrar todos (${values.length})`}
        </button>
      )}
      {note && <p className="filter-note">{note}</p>}
    </div>
  );
}

function RangeFilter({ title, type, names, labels, params, update }: {
  title: string; type: "number" | "date"; names: [string, string]; labels: [string, string];
  params: URLSearchParams; update: (c: Record<string, string | null>) => void;
}) {
  const [low, setLow] = useState(params.get(names[0]) ?? "");
  const [high, setHigh] = useState(params.get(names[1]) ?? "");
  useEffect(() => { setLow(params.get(names[0]) ?? ""); setHigh(params.get(names[1]) ?? ""); }, [params, names]);

  return (
    <form className="filter-group" onSubmit={(e) => { e.preventDefault(); update({ [names[0]]: low, [names[1]]: high }); }}>
      <h3>{title}</h3>
      <div className="range-pair">
        <label>{labels[0]}<input type={type} min={type === "number" ? 0 : undefined} value={low} onChange={(e) => setLow(e.target.value)} /></label>
        <label>{labels[1]}<input type={type} min={type === "number" ? 0 : undefined} value={high} onChange={(e) => setHigh(e.target.value)} /></label>
      </div>
      <button type="submit" className="button button-quiet small" style={{ marginTop: "0.5rem" }}>Aplicar</button>
    </form>
  );
}

function Results({ result, loading, params, update }: {
  result: ContractSearchResult; loading: boolean; params: URLSearchParams; update: (c: Record<string, string | null>) => void;
}) {
  const hasText = Boolean(params.get("q"));
  const sort = params.get("sort") ?? (hasText ? "relevance" : "newest");
  const alerts = useStatus()?.alerts ?? false;
  const filters = filterQuery(params);

  return (
    <div style={{ opacity: loading ? 0.6 : 1 }}>
      <div className="results-head">
        <p aria-live="polite">
          <strong className="total">{plural(result.total, "contrato", "contratos")}</strong>
          {result.total > 0 && <span className="secondary" title={formatEuros(result.totalValue)}> · {formatEurosShort(result.totalValue)} no total</span>}
        </p>
        <label className="sort-control">
          Ordenar por
          <select value={sort} onChange={(e) => update({ sort: e.target.value })}>
            {Object.entries(sortNames)
              .filter(([value]) => hasText || value !== "relevance")
              .map(([value, name]) => <option key={value} value={value}>{name}</option>)}
          </select>
        </label>
      </div>

      {alerts && filters && <AlertForm query={filters} />}

      {result.total === 0 ? (
        <div className="state">
          <p>Nenhum contrato corresponde a esta pesquisa.</p>
          <p className="small">Todas as palavras têm de aparecer no contrato. Experimente menos palavras ou retire filtros.
            Nomes de pessoas singulares não são pesquisáveis.</p>
        </div>
      ) : (
        <>
          <ol className="result-list" start={(result.page - 1) * result.pageSize + 1}>
            {result.hits.map((hit) => <Result key={hit.id} hit={hit} />)}
          </ol>
          <Pagination total={result.total} page={result.page} params={params} />
        </>
      )}
    </div>
  );
}

function Result({ hit }: { hit: ContractHit }) {
  const snippet = hit.highlights.find((h) => h.replace(/<\/?mark>/g, "") !== hit.object) ?? null;
  const authority = hit.authorities[0];
  const awardees = hit.awardees;

  return (
    <li className="result">
      <span className="result-title"><Link to={`/contratos/${hit.id}`}>{hit.object || "Contrato sem objeto"}</Link></span>
      <span className="result-price num" title={formatEuros(hit.price)}>{formatEuros(hit.price)}</span>
      <span className="result-parties">
        {authority ? <PartyLink party={authority} /> : <span className="secondary">Sem entidade adjudicante</span>}
        <span className="arrow" aria-label="adjudicou a">→</span>
        {awardees.length > 0
          ? awardees.map((a, i) => <span key={`${a.entityId}-${i}`}>{i > 0 && ", "}<PartyLink party={a} /></span>)
          : <span className="secondary">adjudicatário não pesquisável</span>}
      </span>
      <span className="result-meta">
        <span>{formatShortDate(hit.signedOn)}</span>
        {hit.procedureType && <span>{hit.procedureType}</span>}
        {hit.mainCpv && <span>{cpvDivisionName(hit.mainCpv)}</span>}
        {hit.municipalities.length > 0 && <span>{hit.municipalities.slice(0, 3).join(", ")}{hit.municipalities.length > 3 ? "…" : ""}</span>}
      </span>
      {snippet && <p className="result-snippet"><Highlight fragment={snippet} /></p>}
      {hit.signals.length > 0 && (
        <p className="result-signals">
          {hit.signals.map((s) => <Link key={s} to={signalHref(s)} className="signal-tag">{signalNames[s] ?? s}</Link>)}
        </p>
      )}
    </li>
  );
}

function PartyLink({ party }: { party: { entityId: number | null; name: string | null } }) {
  return party.entityId
    ? <Link to={`/entidades/${party.entityId}`}>{party.name}</Link>
    : <span>{party.name}</span>;
}

export function Highlight({ fragment }: { fragment: string }) {
  return <>{highlightParts(fragment).map((p, i) => (p.marked ? <mark key={i}>{p.text}</mark> : <span key={i}>{p.text}</span>))}</>;
}

function Pagination({ total, page, params }: { total: number; page: number; params: URLSearchParams }) {
  const last = Math.min(Math.ceil(total / pageSize), Math.floor(maxResultWindow / pageSize));
  if (last <= 1) return null;

  const href = (p: number) => {
    const next = new URLSearchParams(params);
    if (p === 1) next.delete("page"); else next.set("page", String(p));
    return `?${searchQuery(next)}`;
  };
  const pages = [...new Set([1, page - 2, page - 1, page, page + 1, page + 2, last])].filter((p) => p >= 1 && p <= last).sort((a, b) => a - b);

  return (
    <nav className="pagination" aria-label="Páginas de resultados">
      {page > 1 && <Link to={href(page - 1)} rel="prev">Anterior</Link>}
      {pages.map((p, i) => (
        <span key={p} style={{ display: "contents" }}>
          {i > 0 && p - (pages[i - 1] ?? p) > 1 && <span className="gap" aria-hidden="true">…</span>}
          {p === page ? <span aria-current="page">{p}</span> : <Link to={href(p)}>{p}</Link>}
        </span>
      ))}
      {page < last && <Link to={href(page + 1)} rel="next">Seguinte</Link>}
      {Math.ceil(total / pageSize) > last && (
        <span className="gap small">Só os primeiros {formatCount(maxResultWindow)} resultados podem ser paginados; refine a pesquisa.</span>
      )}
    </nav>
  );
}

// The API explains invalid queries in English, for developers; people read these instead.
const fieldMessages: Record<string, string> = {
  page: `Só é possível paginar os primeiros ${formatCount(maxResultWindow)} resultados. Refine a pesquisa.`,
  pageSize: "O número de resultados por página vai de 1 a 50.",
  minPrice: "O preço mínimo é maior do que o máximo.",
  signedFrom: "A data de início é posterior à data de fim.",
  cpv: "Um código CPV tem só algarismos e um hífen, por exemplo 45233140-2.",
  sort: "Ordenação desconhecida.",
};

function SearchError({ error, retry }: { error: import("../api").ApiError; retry: () => void }) {
  const messages = Object.keys(error.errors).map((field) => fieldMessages[field] ?? "Um dos filtros não é válido.");
  if (error.status === 400 && messages.length > 0) {
    return (
      <div role="alert" className="state">
        <p className="state-error">Esta pesquisa não é válida:</p>
        <ul>{messages.map((m) => <li key={m}>{m}</li>)}</ul>
      </div>
    );
  }
  return <ErrorState error={error} retry={retry} />;
}
