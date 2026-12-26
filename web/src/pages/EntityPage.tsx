import { useState } from "react";
import { Link, useParams } from "react-router";
import type { Counterpart, EntityView, Role } from "../api";
import { formatCount, formatEuros, formatEurosShort, formatShortDate, plural } from "../format";
import { countryName, cpvDivisionName, roleNames, signalHref, signalNames } from "../labels";
import { BarList, ColumnChart, type Datum } from "../components/Charts";
import { ErrorState, Loading, useTitle } from "../components/States";
import { useApi } from "../useApi";

export function EntityPage() {
  const { id } = useParams();
  const valid = /^\d+$/.test(id ?? "");
  const result = useApi<EntityView>(valid ? `/api/entities/${id}` : null);
  useTitle(result.data?.name ?? undefined);

  if (!valid) return <p className="state">Este endereço não corresponde a nenhuma entidade.</p>;
  if (result.state === "error") return <ErrorState error={result.error} retry={result.retry} />;
  if (!result.data) return <Loading />;
  return <Entity entity={result.data} />;
}

type Measure = "value" | "contracts";

function Entity({ entity: e }: { entity: EntityView }) {
  // The role this entity has most often leads the page; most entities only ever have one.
  const roles: Role[] = e.asAuthority.contracts >= e.asAwardee.contracts ? ["authority", "awardee"] : ["awardee", "authority"];
  const present = roles.filter((r) => (r === "authority" ? e.asAuthority.contracts : e.asAwardee.contracts) > 0);
  const [role, setRole] = useState<Role>(present[0] ?? "authority");

  return (
    <article>
      <header className="page-head">
        <p className="eyebrow">{present.map((r) => roleNames[r]).join(" e ") || "Entidade"}</p>
        <h1>{e.name}</h1>
        <p className="lede">
          {e.country === "PRT" ? <>NIF <span className="num">{e.identifier}</span></> : <>{countryName(e.country)} · identificador <span className="num">{e.identifier}</span></>}
          {" · "}contratos de {formatShortDate(e.firstSignedOn)} a {formatShortDate(e.lastSignedOn)}
          {e.nameCount > 1 && <> · {plural(e.nameCount, "grafia", "grafias")} do nome nos registos</>}
        </p>
      </header>

      <dl className="stats">
        {present.map((r) => {
          const totals = r === "authority" ? e.asAuthority : e.asAwardee;
          return (
            <div className="stat" key={r}>
              <dt>{r === "authority" ? "Contratou, como entidade adjudicante" : "Recebeu, como adjudicatário"}</dt>
              <dd title={formatEuros(totals.value)}>
                {formatEurosShort(totals.value)}
                <span className="detail">em {plural(totals.contracts, "contrato", "contratos")} ·{" "}
                  <Link to={`/?${r}=${e.id}`}>ver contratos</Link></span>
              </dd>
            </div>
          );
        })}
      </dl>
      <p className="small secondary">Os valores somam os preços contratuais positivos dos contratos ainda publicados. Um contrato conta uma vez, mesmo que a entidade apareça nele duas vezes.</p>

      {present.length > 1 && (
        <div className="segmented" role="group" aria-label="Papel da entidade" style={{ marginTop: "1rem" }}>
          {present.map((r) => (
            <button key={r} type="button" aria-pressed={role === r} onClick={() => setRole(r)}>{roleNames[r]}</button>
          ))}
        </div>
      )}

      <RoleCharts entity={e} role={role} />

      <section>
        <h2>{role === "authority" ? "Adjudicatários com mais contratos" : "Entidades adjudicantes com mais contratos"}</h2>
        <CounterpartTable rows={role === "authority" ? e.topAwardees : e.topAuthorities} />
        {role === "authority" && (
          <p className="small secondary">Pessoas singulares e adjudicatários sem NIF válido nunca aparecem nesta lista.</p>
        )}
      </section>

      <EntitySignals entity={e} />

      <Names entity={e} />
    </article>
  );
}

function RoleCharts({ entity: e, role }: { entity: EntityView; role: Role }) {
  const [measure, setMeasure] = useState<Measure>("value");
  const format = measure === "value" ? formatEurosShort : formatCount;
  const exact = (contracts: number, value: number) =>
    measure === "value" ? `${formatEuros(value)} · ${plural(contracts, "contrato", "contratos")}` : plural(contracts, "contrato", "contratos");

  // Every year between the first and the last, so a year without contracts shows as a gap.
  const years = e.byYear.filter((y) => y.role === role);
  const first = Math.min(...years.map((y) => y.year));
  const last = Math.max(...years.map((y) => y.year));
  const byYear: Datum[] = years.length === 0 ? [] : Array.from({ length: last - first + 1 }, (_, i) => {
    const row = years.find((y) => y.year === first + i);
    return { key: String(first + i), label: String(first + i), value: row ? row[measure] : 0, exact: exact(row?.contracts ?? 0, row?.value ?? 0) };
  });

  const top = <T extends { contracts: number; value: number }>(rows: T[], key: (r: T) => string, label: (r: T) => string): Datum[] => {
    const sorted = [...rows].sort((a, b) => b[measure] - a[measure]);
    const shown = sorted.slice(0, 8);
    const rest = sorted.slice(8);
    const data = shown.map((r) => ({ key: key(r), label: label(r), value: r[measure], exact: exact(r.contracts, r.value) }));
    if (rest.length > 0) {
      const contracts = rest.reduce((s, r) => s + r.contracts, 0);
      const value = rest.reduce((s, r) => s + r.value, 0);
      data.push({ key: "outros", label: `Outros (${rest.length})`, value: measure === "value" ? value : contracts, exact: exact(contracts, value) });
    }
    return data;
  };

  const procedures = top(e.byProcedure.filter((p) => p.role === role), (p) => p.procedureType ?? "none", (p) => p.procedureType ?? "Sem procedimento");
  const cpvs = top(e.byCpvDivision.filter((p) => p.role === role), (p) => p.cpvDivision ?? "none", (p) => cpvDivisionName(p.cpvDivision));

  const toggle = (
    <span className="segmented" role="group" aria-label="Medida">
      <button type="button" aria-pressed={measure === "value"} onClick={() => setMeasure("value")}>Valor</button>
      <button type="button" aria-pressed={measure === "contracts"} onClick={() => setMeasure("contracts")}>Contratos</button>
    </span>
  );
  const valueName = measure === "value" ? "Valor" : "Contratos";
  const what = measure === "value" ? "Valor dos contratos" : "Número de contratos";

  return (
    <section>
      <h2>Ao longo do tempo</h2>
      <ColumnChart title={`${what} por ano de celebração`} data={byYear} format={format} valueName={valueName} controls={toggle} />
      <div className="two-columns">
        <BarList title={`${what} por procedimento`} data={procedures} format={format} valueName={valueName} />
        <BarList title={`${what} por área (CPV)`} data={cpvs} format={format} valueName={valueName} />
      </div>
    </section>
  );
}

function CounterpartTable({ rows }: { rows: Counterpart[] }) {
  if (rows.length === 0) return <p className="secondary">Nenhuma entidade identificada por NIF.</p>;
  return (
    <div className="table-scroll">
      <table>
        <thead><tr><th scope="col">Entidade</th><th scope="col" className="num">Contratos</th><th scope="col" className="num">Valor</th></tr></thead>
        <tbody>
          {rows.map((r) => (
            <tr key={r.entityId}>
              <td><Link to={`/entidades/${r.entityId}`}>{r.name}</Link></td>
              <td className="num">{formatCount(r.contracts)}</td>
              <td className="num">{formatEuros(r.value)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

// CA-05: every spelling found in the data is listed.
function Names({ entity: e }: { entity: EntityView }) {
  const [all, setAll] = useState(false);
  if (e.names.length <= 1) return null;
  const shown = all ? e.names : e.names.slice(0, 20);
  return (
    <section>
      <h2>Como o nome aparece nos registos</h2>
      <p className="secondary small">
        {plural(e.names.length, "grafia diferente", "grafias diferentes")}, com o número de contratos em que cada uma aparece.
        O nome mostrado no topo é o mais usado nos últimos dois anos.
      </p>
      <ul className="names-list">
        {shown.map((n) => <li key={n.name}><span>{n.name}</span><span className="num secondary">{formatCount(n.contracts)}</span></li>)}
      </ul>
      {e.names.length > 20 && (
        <button type="button" className="link-button small" onClick={() => setAll(!all)} style={{ marginTop: "0.75rem" }}>
          {all ? "Mostrar menos" : `Mostrar as ${formatCount(e.names.length)} grafias`}
        </button>
      )}
    </section>
  );
}

function EntitySignals({ entity: e }: { entity: EntityView }) {
  if (e.signals.length === 0) return null;
  return (
    <section aria-labelledby="sinais">
      <h2 id="sinais">Sinais nos contratos</h2>
      <ul className="signal-facts">
        {e.signals.map((s) => (
          <li key={`${s.role}-${s.signal}`}>
            <Link to={signalHref(s.signal)}><strong>{signalNames[s.signal] ?? s.signal}</strong></Link>
            <span className="secondary small">
              {plural(s.contracts, "contrato", "contratos")} em que é {s.role === "authority" ? "entidade adjudicante" : "adjudicatário"} ·{" "}
              <Link to={`/?${s.role}=${e.id}&signal=${s.signal}&sort=newest`}>ver estes contratos</Link>
            </span>
          </li>
        ))}
      </ul>
      <p className="small secondary">Um sinal não é prova de irregularidade: descreve um padrão nos dados publicados.</p>
    </section>
  );
}
