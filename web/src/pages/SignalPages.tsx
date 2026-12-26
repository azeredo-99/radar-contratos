import type { ReactNode } from "react";
import { Link, useParams } from "react-router";
import type { SignalCode, SignalSummary } from "../api";
import { ColumnChart } from "../components/Charts";
import { ErrorState, Loading, useTitle } from "../components/States";
import { formatCount } from "../format";
import { signalHref, signalNames, signalSlugs } from "../labels";
import { NotFoundPage } from "./AboutPage";
import { useApi } from "../useApi";

/** Said on every signal page: a signal is a fact that deserves a look, never a finding. */
function NotEvidence() {
  return (
    <p className="notice">
      Um sinal não é prova de irregularidade. Descreve um padrão nos dados publicados que pode justificar
      uma leitura mais atenta. Há explicações legítimas que os dados não mostram, e os próprios dados podem ter erros.
    </p>
  );
}

function percent(flagged: number, evaluated: number): string {
  if (evaluated === 0) return "—";
  return `${new Intl.NumberFormat("pt-PT", { maximumFractionDigits: 1 }).format((100 * flagged) / evaluated)} %`;
}

export function SignalsPage() {
  const result = useApi<SignalSummary[]>("/api/signals");
  useTitle("Sinais");

  return (
    <article>
      <header className="page-head">
        <h1>Sinais</h1>
        <p className="lede">
          Regras simples e escritas, aplicadas a todos os contratos depois de cada atualização. Cada sinal tem uma
          definição com a regra, o limiar, a fonte e o que a regra não consegue ver.
        </p>
      </header>
      <NotEvidence />
      {result.state === "error" ? <ErrorState error={result.error} retry={result.retry} />
        : !result.data ? <Loading />
        : (
          <ul className="signal-list">
            {result.data.map((s) => (
              <li key={s.code}>
                <h2><Link to={signalHref(s.code)}>{signalNames[s.code]}</Link></h2>
                <p>{summaries[s.code]}</p>
                <p className="secondary">
                  {formatCount(s.flagged)} de {formatCount(s.evaluated)} contratos analisados ({percent(s.flagged, s.evaluated)}).
                  {" "}<Link to={`/?signal=${s.code}&sort=newest`}>Ver os contratos</Link>
                </p>
              </li>
            ))}
          </ul>
        )}
    </article>
  );
}

const summaries: Record<SignalCode, string> = {
  direct_award_after_limit:
    "Um ajuste direto feito pelo valor a uma empresa que já tinha recebido da mesma entidade, por ajustes diretos pelo valor, " +
    "contratos que somavam o limite do artigo 113.º do Código dos Contratos Públicos.",
  single_bid: "Um concurso público, aberto a qualquer empresa, em que só um concorrente apresentou proposta.",
};

export function SignalPage() {
  const { slug } = useParams();
  const code = (Object.keys(signalSlugs) as SignalCode[]).find((c) => signalSlugs[c] === slug);
  const result = useApi<SignalSummary[]>(code ? "/api/signals" : null);
  useTitle(code ? signalNames[code] : undefined);
  if (!code) return <NotFoundPage />;

  const summary = result.data?.find((s) => s.code === code);
  return (
    <article className="signal-page">
      <header className="page-head">
        <p className="eyebrow"><Link to="/sinais">Sinais</Link></p>
        <h1>{signalNames[code]}</h1>
        <p className="lede">{summaries[code]}</p>
      </header>
      <NotEvidence />
      <div className="prose">{definitions[code]}</div>

      <h2>Contratos analisados e assinalados</h2>
      {result.state === "error" ? <ErrorState error={result.error} retry={result.retry} />
        : !summary ? <Loading />
        : <SignalYears summary={summary} />}
    </article>
  );
}

function SignalYears({ summary }: { summary: SignalSummary }) {
  return (
    <>
      <p>
        {formatCount(summary.flagged)} de {formatCount(summary.evaluated)} contratos analisados
        ({percent(summary.flagged, summary.evaluated)}). <Link to={`/?signal=${summary.code}&sort=newest`}>Ver os contratos assinalados</Link>
      </p>
      <ColumnChart title="Contratos assinalados, por ano de celebração" valueName="Contratos"
        data={summary.byYear.map((y) => ({ key: String(y.year), label: String(y.year), value: y.flagged }))} format={formatCount} />
      <div className="table-scroll">
        <table>
          <thead>
            <tr>
              <th scope="col">Ano</th>
              <th scope="col" className="num">Analisados</th>
              <th scope="col" className="num">Assinalados</th>
              <th scope="col" className="num">Percentagem</th>
            </tr>
          </thead>
          <tbody>
            {summary.byYear.map((y) => (
              <tr key={y.year}>
                <th scope="row">{y.year}</th>
                <td className="num">{formatCount(y.evaluated)}</td>
                <td className="num">
                  <Link to={`/?signal=${summary.code}&from=${y.year}-01-01&to=${y.year}-12-31&sort=newest`}>{formatCount(y.flagged)}</Link>
                </td>
                <td className="num">{percent(y.flagged, y.evaluated)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>
    </>
  );
}

const definitions: Record<SignalCode, ReactNode> = {
  direct_award_after_limit: (
    <>
      <h2>A regra</h2>
      <p>
        Um contrato é assinalado quando reúne estas condições:
      </p>
      <ol>
        <li>
          Foi celebrado por ajuste direto do regime geral, com a fundamentação do critério do valor: artigo 20.º, n.º 1,
          alínea d), para bens e serviços, ou artigo 19.º, alínea d), para empreitadas.
        </li>
        <li>
          Antes da decisão de adjudicação, a mesma entidade adjudicante já tinha celebrado com o mesmo adjudicatário
          contratos por ajuste direto pelo valor, do mesmo artigo. Contam os contratos celebrados no ano da decisão e nos dois anos anteriores.
        </li>
        <li>
          O preço contratual desses contratos anteriores somava 20 000 € ou mais, para bens e serviços, ou 30 000 € ou mais,
          para empreitadas.
        </li>
      </ol>
      <p>
        A página de cada contrato assinalado mostra a soma, o número de contratos anteriores e ligações para os mais recentes.
      </p>

      <h2>Porquê esta regra</h2>
      <p>
        O artigo 113.º, n.º 2, do Código dos Contratos Públicos impede que uma entidade adjudicante convide para um novo ajuste
        direto pelo valor uma empresa a quem já adjudicou, no ano económico em curso e nos dois anteriores, por ajustes diretos
        pelo valor, contratos que somam esses limites. Segundo a{" "}
        <a href="https://www.base.gov.pt/Base4/media/1pklcuvi/orientacao_tecnica_impic_ccp_final_2018-1.pdf">Orientação Técnica 01/CCP/2018 do IMPIC</a>:
      </p>
      <ul>
        <li>só contam as adjudicações por ajuste direto adotado pelo critério do valor, e não as feitas por critérios materiais (artigos 24.º a 27.º);</li>
        <li>a soma é feita por entidade, sem olhar ao tipo de prestação (código CPV);</li>
        <li>ajustes diretos e consultas prévias contam-se em separado, cada um com os seus limites;</li>
        <li>contam os contratos anteriores a 1 de janeiro de 2018.</li>
      </ul>
      <p>
        Por isso o sinal só avalia contratos celebrados a partir de 2018, mas soma também os ajustes diretos pelo valor anteriores
        (artigos 19.º e 20.º, alínea a), na versão do código anterior a 2018).
      </p>

      <h2>O que a regra não vê</h2>
      <ul>
        <li>
          <strong>A revisão de 2026.</strong> O Decreto-Lei n.º 177/2026, de 4 de setembro, alterou os limiares do código para os
          procedimentos iniciados a partir de 1 de outubro de 2026. Os dados não indicam quando começou o procedimento, e os
          novos limites do artigo 113.º ainda não foram confirmados aqui. Por isso só são avaliados os contratos celebrados até
          30 de setembro de 2026.
        </li>
        <li>
          <strong>A data do convite.</strong> A lei olha para o momento do convite, que os dados não têm. É usada a data da decisão
          de adjudicação ou, quando falta, a data de celebração.
        </li>
        <li>
          <strong>Serviços com o mesmo NIF.</strong> No Estado e nas regiões autónomas a soma faz-se por gabinete ou serviço; nos
          municípios, à parte para cada serviço municipalizado. Os dados identificam a entidade pelo NIF, que pode juntar
          serviços que a lei conta em separado.
        </li>
        <li>
          <strong>A fundamentação publicada.</strong> O sinal lê o texto da fundamentação. Um contrato com a fundamentação mal
          preenchida fica de fora ou pode ser mal classificado.
        </li>
        <li>
          <strong>Só contratos simples.</strong> Só entram contratos com uma entidade adjudicante e um adjudicatário identificado
          por NIF. Contratos com pessoas singulares nunca entram (são excluídos de todas as análises).
        </li>
        <li>
          <strong>Só o «Ajuste Direto Regime Geral».</strong> Outros ajustes diretos que contam para o limite e não estão publicados
          com esse tipo de procedimento não são somados.
        </li>
        <li>
          <strong>O preço contratual.</strong> É usado o preço contratual publicado, não o preço efetivamente pago.
        </li>
      </ul>
    </>
  ),
  single_bid: (
    <>
      <h2>A regra</h2>
      <p>
        Um contrato é assinalado quando foi celebrado por concurso público e a lista de concorrentes publicada no Portal BASE
        tem um só nome.
      </p>

      <h2>Porquê esta regra</h2>
      <p>
        O concurso público está aberto a qualquer empresa. Quando só uma apresenta proposta, a entidade adjudicante não pôde
        comparar preços nem condições. A proporção de procedimentos com uma só proposta é um indicador comum de concorrência
        em contratação pública, usado por exemplo pela Comissão Europeia no painel de avaliação do mercado único.
      </p>

      <h2>O que a regra não vê</h2>
      <ul>
        <li>
          <strong>Concursos sem lista de concorrentes.</strong> A lista é preenchida pela entidade adjudicante e falta em cerca de
          um quarto dos concursos públicos. Esses contratos não são analisados nem contam para a percentagem.
        </li>
        <li>
          <strong>O porquê.</strong> Um só concorrente pode resultar de um mercado pequeno, de uma prestação muito específica, de
          um prazo curto ou de um caderno de encargos exigente. Os dados não dizem qual.
        </li>
        <li>
          <strong>Propostas excluídas.</strong> Os dados não dizem se a lista inclui as propostas excluídas. O sinal conta os nomes
          que estão na lista.
        </li>
        <li>
          <strong>Outros procedimentos.</strong> Só os concursos públicos são lidos. Nas consultas prévias e nos ajustes diretos é a
          entidade que escolhe quem convida, por isso um só concorrente não tem o mesmo significado.
        </li>
      </ul>
    </>
  ),
};
