import { Link, useParams } from "react-router";
import type { ChangeView, ContractView, PartyView, SignalView } from "../api";
import { formatDate, formatEuros, formatCount, plural } from "../format";
import { countryName, cpvDivisionName, fieldNames, problemDefinition, problemName, signalHref, signalNames } from "../labels";
import { ErrorState, Loading, useTitle } from "../components/States";
import { useApi } from "../useApi";

export function ContractPage() {
  const { id } = useParams();
  const result = useApi<ContractView>(/^\d+$/.test(id ?? "") ? `/api/contracts/${id}` : null);
  useTitle(result.data?.object ?? undefined);

  if (!/^\d+$/.test(id ?? "")) return <p className="state">Este endereço não corresponde a nenhum contrato.</p>;
  if (result.state === "error") return <ErrorState error={result.error} retry={result.retry} />;
  if (!result.data) return <Loading />;
  return <Contract contract={result.data} />;
}

function Contract({ contract: c }: { contract: ContractView }) {
  const facts: [string, React.ReactNode][] = [
    ["Preço contratual", <span className="num">{formatEuros(c.price)}</span>],
    ["Preço base do procedimento", <span className="num">{formatEuros(c.basePrice)}</span>],
    ["Preço total efetivo", c.effectivePrice ? <span className="num">{formatEuros(c.effectivePrice)}</span> : "—"],
    ["Data de celebração", formatDate(c.signedOn)],
    ["Data de publicação", formatDate(c.publishedOn)],
    ["Decisão de adjudicação", formatDate(c.awardDecidedOn)],
    ["Data de fecho", formatDate(c.closedOn)],
    ["Prazo de execução", c.executionDays != null ? `${formatCount(c.executionDays)} dias` : "—"],
    ["Procedimento", c.procedureType ?? "—"],
    ["Tipo de contrato", c.contractTypes.join(", ") || "—"],
    ["CPV principal", c.mainCpv ? <><span className="num">{c.mainCpv}</span> <span className="secondary">· {cpvDivisionName(c.mainCpv)}</span></> : "—"],
    ["Local de execução", c.places.join("; ") || "—"],
    ["Procedimento centralizado", c.centralised == null ? "—" : c.centralised ? "Sim" : "Não"],
    ["Estado", c.status || "—"],
  ];

  return (
    <article>
      <header className="page-head">
        <p className="eyebrow">Contrato n.º {c.id}</p>
        <h1>{c.object || "Contrato sem objeto"}</h1>
        {c.description && c.description !== c.object && <p className="lede">{c.description}</p>}
      </header>

      {c.missingFromLatestFile && (
        <p className="note note-warning">
          Este contrato já não aparece no ficheiro mais recente do Portal BASE. Mantém-se aqui como foi publicado da última vez.
        </p>
      )}

      <dl className="facts">
        {facts.map(([term, value]) => <div key={term}><dt>{term}</dt><dd>{value}</dd></div>)}
      </dl>

      {c.legalBasis && <p className="small secondary" style={{ marginTop: "1rem" }}><strong>Fundamentação:</strong> {c.legalBasis}{c.regime && <> · <strong>Regime:</strong> {c.regime}</>}</p>}

      <div className="parties">
        <section>
          <h2>Entidade adjudicante</h2>
          <Parties parties={c.authorities} />
        </section>
        <section>
          <h2>{c.awardees.length > 1 ? "Adjudicatários" : "Adjudicatário"}</h2>
          <Parties parties={c.awardees} />
        </section>
      </div>

      {c.signals.length > 0 && (
        <section aria-labelledby="sinais">
          <h2 id="sinais">Sinais</h2>
          <ul className="signal-facts">
            {c.signals.map((s) => <li key={s.code}><SignalFact signal={s} /></li>)}
          </ul>
          <p className="small secondary">
            Um sinal não é prova de irregularidade: descreve um padrão nos dados publicados. Cada definição explica a regra e o que ela não consegue ver.
          </p>
        </section>
      )}

      {c.problems.length > 0 && (
        <section>
          <h2>Problemas nos dados</h2>
          <ul className="problem-list">
            {c.problems.map((p) => (
              <li key={p}><strong>{problemName(p)}</strong>{problemDefinition(p) && <span className="secondary small">{problemDefinition(p)}</span>}</li>
            ))}
          </ul>
          <p className="small"><Link to="/qualidade">Como são contados os problemas</Link></p>
        </section>
      )}

      <section>
        <h2>Alterações entre versões</h2>
        {c.changes.length === 0
          ? <p className="secondary">Nenhuma: o contrato está como foi carregado da primeira vez.</p>
          : <Changes changes={c.changes} />}
      </section>

      <section>
        <h2>Registo publicado</h2>
        <p>
          <a href={c.sourceUrl}>Ver este contrato no Portal BASE</a>
          <span className="secondary small"> · base.gov.pt</span>
        </p>
        {c.published !== null && <details>
          <summary>Todos os campos, tal como publicados</summary>
          <p className="small secondary">Os números de contribuinte de pessoas singulares foram retirados.</p>
          <pre className="record">{JSON.stringify(c.published, null, 2)}</pre>
        </details>}
      </section>
    </article>
  );
}

function Parties({ parties }: { parties: PartyView[] }) {
  if (parties.length === 0) return <p className="secondary">Não indicado no registo.</p>;
  return (
    <ul className="party-list">
      {parties.map((p, i) => (
        <li key={`${p.role}-${i}`}>
          <div className="party-name">
            {p.entityId ? <Link to={`/entidades/${p.entityId}`}>{p.entityName ?? p.name}</Link> : p.name || "Sem nome"}
          </div>
          <div className="small secondary">
            {p.isIndividual
              ? "Pessoa singular ou sem NIF válido: não tem página própria nem aparece nas pesquisas."
              : <>NIF <span className="num">{p.nif ?? "—"}</span>{p.country && p.country !== "PRT" && <> · {countryName(p.country)}</>}</>}
            {p.entityName && p.name && p.entityName !== p.name && <div>Neste contrato: «{p.name}»</div>}
          </div>
        </li>
      ))}
    </ul>
  );
}

function Changes({ changes }: { changes: ChangeView[] }) {
  return (
    <div className="table-scroll">
      <table>
        <thead><tr><th scope="col">Carregamento</th><th scope="col">Campo</th><th scope="col">Antes</th><th scope="col">Depois</th></tr></thead>
        <tbody>
          {changes.map((change, i) => (
            <tr key={i}>
              <td className="num">n.º {change.runId}</td>
              <td>{fieldNames[change.field] ?? change.field}</td>
              <td><Value value={change.oldValue} /></td>
              <td><Value value={change.newValue} /></td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function Value({ value }: { value: unknown }) {
  if (value === null || value === undefined || value === "") return <span className="secondary">vazio</span>;
  if (typeof value === "string" || typeof value === "number" || typeof value === "boolean") return <>{String(value)}</>;
  return <code className="small">{JSON.stringify(value)}</code>;
}

/** What the signal found, in facts: the sums and the earlier contracts, never a judgement. */
function SignalFact({ signal: s }: { signal: SignalView }) {
  const name = <Link to={signalHref(s.code)}><strong>{signalNames[s.code] ?? s.code}</strong></Link>;
  if (s.code === "single_bid") {
    return <>{name}<span className="secondary small">A lista de concorrentes publicada tem um só nome.</span></>;
  }

  const d = s.details;
  const works = d.article === 19;
  return (
    <>
      {name}
      <span className="secondary small">
        Antes da decisão de adjudicação, esta entidade adjudicante já tinha celebrado com o mesmo adjudicatário{" "}
        {plural(d.priorCount ?? 0, "contrato", "contratos")} por ajuste direto pelo valor ({works ? "empreitadas, artigo 19.º" : "bens e serviços, artigo 20.º"}),
        desde {d.fromYear}, no total de <span className="num">{formatEuros(d.priorTotal ?? 0)}</span>. O limite do artigo 113.º, n.º 2, é{" "}
        <span className="num">{formatEuros(d.limit ?? 0)}</span>.
      </span>
      {d.priorContracts && d.priorContracts.length > 0 && (
        <span className="small">
          {(d.priorCount ?? 0) > d.priorContracts.length ? `Os ${d.priorContracts.length} mais recentes: ` : "Os contratos anteriores: "}
          {d.priorContracts.map((id, i) => <span key={id}>{i > 0 && ", "}<Link to={`/contratos/${id}`}>n.º {id}</Link></span>)}
        </span>
      )}
    </>
  );
}
