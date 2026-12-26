import { useEffect, useState, type FormEvent } from "react";
import { Link, useSearchParams } from "react-router";
import type { EntitySummary } from "../api";
import { formatCount } from "../format";
import { countryName } from "../labels";
import { ErrorState, Loading, useTitle } from "../components/States";
import { useApi } from "../useApi";

export function EntitiesPage() {
  const [params, setParams] = useSearchParams();
  const q = params.get("q")?.trim() ?? "";
  const result = useApi<EntitySummary[]>(q.length >= 3 ? `/api/entities?${new URLSearchParams({ q, limit: "50" })}` : null);
  const [value, setValue] = useState(q);
  useEffect(() => setValue(q), [q]);
  useTitle(q ? `Entidades: «${q}»` : "Entidades");

  const submit = (event: FormEvent) => {
    event.preventDefault();
    setParams(value.trim() ? { q: value.trim() } : {});
  };

  return (
    <>
      <div className="search-intro">
        <h1>Entidades</h1>
        <p>
          Entidades adjudicantes e empresas, identificadas pelo NIF. Pesquise por qualquer grafia do nome, com ou sem
          acentos, ou pelo NIF. Pessoas singulares não têm página própria.
        </p>
        <form role="search" className="search-bar" onSubmit={submit}>
          <label htmlFor="entity-q" className="visually-hidden">Nome ou NIF</label>
          <input id="entity-q" type="search" value={value} onChange={(e) => setValue(e.target.value)}
            placeholder="Ex.: municipio de braga, 500100144" autoComplete="off" />
          <button type="submit" className="button">Procurar</button>
        </form>
      </div>

      {q.length > 0 && q.length < 3 ? (
        <p className="state">Escreva pelo menos 3 letras do nome ou o NIF.</p>
      ) : q.length === 0 ? null : result.state === "error" ? (
        <ErrorState error={result.error} retry={result.retry} />
      ) : !result.data ? (
        <Loading label="A procurar…" />
      ) : result.data.length === 0 ? (
        <p className="state">Nenhuma entidade com esse nome ou NIF. As palavras têm de aparecer pela ordem em que as escreveu.</p>
      ) : (
        <div className="table-scroll" style={{ opacity: result.state === "loading" ? 0.6 : 1 }}>
          <table>
            <caption>{result.data.length === 50 ? "As 50 entidades com mais contratos" : `${result.data.length} entidades`}, das que têm mais contratos para as que têm menos.</caption>
            <thead>
              <tr>
                <th scope="col">Entidade</th>
                <th scope="col">NIF</th>
                <th scope="col" className="num">Como adjudicante</th>
                <th scope="col" className="num">Como adjudicatário</th>
              </tr>
            </thead>
            <tbody>
              {result.data.map((e) => (
                <tr key={e.id}>
                  <td><Link to={`/entidades/${e.id}`}>{e.name}</Link></td>
                  <td className="num">{e.identifier}{e.country !== "PRT" && <span className="secondary"> · {countryName(e.country)}</span>}</td>
                  <td className="num">{e.authorityContracts ? formatCount(e.authorityContracts) : "—"}</td>
                  <td className="num">{e.awardeeContracts ? formatCount(e.awardeeContracts) : "—"}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </>
  );
}
