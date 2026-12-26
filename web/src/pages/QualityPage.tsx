import type { QualityView } from "../api";
import { formatCount, formatDateTime } from "../format";
import { problemDefinition, problemName } from "../labels";
import { useStatus } from "../components/Layout";
import { ErrorState, Loading, useTitle } from "../components/States";
import { useApi } from "../useApi";

export function QualityPage() {
  const result = useApi<QualityView>("/api/quality");
  const status = useStatus();
  useTitle("Qualidade dos dados");

  return (
    <article>
      <header className="page-head">
        <h1>Qualidade dos dados</h1>
        <p className="lede">
          Os problemas encontrados ao ler cada ficheiro anual do Portal BASE. Os contratos com problemas continuam
          pesquisáveis; os problemas ficam assinalados na página de cada contrato.
        </p>
      </header>
      {result.state === "error" ? <ErrorState error={result.error} retry={result.retry} />
        : !result.data ? <Loading />
        : <Quality quality={result.data} loadedAt={status?.lastSuccessfulRun?.finishedAt} />}
    </article>
  );
}

function Quality({ quality, loadedAt }: { quality: QualityView; loadedAt?: string | null }) {
  const codes = Object.keys(quality.totals);
  const read = quality.years.reduce((sum, y) => sum + y.read, 0);

  return (
    <>
      <p>
        {formatCount(read)} registos lidos na última versão de cada ficheiro{loadedAt && <>, até {formatDateTime(loadedAt)}</>}.
        Um contrato pode ter mais do que um problema.
      </p>
      <div className="table-scroll">
        <table>
          <thead>
            <tr><th scope="col">Problema</th><th scope="col">O que significa</th><th scope="col" className="num">Ocorrências</th></tr>
          </thead>
          <tbody>
            {codes.map((code) => (
              <tr key={code}>
                <th scope="row">{problemName(code)}</th>
                <td className="secondary">{problemDefinition(code) ?? quality.definitions[code.split(":")[0] ?? code]}</td>
                <td className="num">{formatCount(quality.totals[code] ?? 0)}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      <h2>Por ano</h2>
      <div className="table-scroll">
        <table>
          <thead>
            <tr>
              <th scope="col">Ficheiro</th>
              <th scope="col" className="num">Registos</th>
              <th scope="col" className="num">Rejeitados</th>
              {codes.map((code) => <th key={code} scope="col" className="num">{problemName(code)}</th>)}
            </tr>
          </thead>
          <tbody>
            {quality.years.map((y) => (
              <tr key={y.year}>
                <th scope="row" className="num">{y.year}</th>
                <td className="num">{formatCount(y.read)}</td>
                <td className="num">{formatCount(y.rejected)}</td>
                {codes.map((code) => <td key={code} className="num">{formatCount(y.problems[code] ?? y.rejections[code] ?? 0)}</td>)}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      <p className="note">
        Um adjudicatário sem NIF é guardado só no seu contrato e nunca é juntado a outro com o mesmo nome: dois nomes
        iguais podem ser pessoas ou empresas diferentes.
      </p>
    </>
  );
}
