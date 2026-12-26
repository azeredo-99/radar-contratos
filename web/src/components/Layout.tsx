import { createContext, useContext, useEffect } from "react";
import { NavLink, Outlet, useLocation } from "react-router";
import type { StatusView } from "../api";
import { formatCount, formatDateTime } from "../format";
import { useApi } from "../useApi";

const StatusContext = createContext<StatusView | undefined>(undefined);

/** The data status, read once for the whole app (RF-08: every page shows the date of the data). */
export function useStatus(): StatusView | undefined {
  return useContext(StatusContext);
}

export function Layout() {
  const status = useApi<StatusView>("/api/status");
  const location = useLocation();

  // A new page starts at the top, and screen readers hear its title.
  useEffect(() => {
    window.scrollTo(0, 0);
  }, [location.pathname]);

  return (
    <StatusContext.Provider value={status.data}>
      <a className="skip-link" href="#conteudo">Saltar para o conteúdo</a>
      <header className="site-header">
        <div className="site-header-inner">
          <NavLink to="/" className="brand">
            Radar <span>de Contratos Públicos</span>
          </NavLink>
          <nav className="site-nav" aria-label="Principal">
            <NavLink to="/" end>Contratos</NavLink>
            <NavLink to="/entidades">Entidades</NavLink>
            <NavLink to="/sinais">Sinais</NavLink>
            <NavLink to="/qualidade">Qualidade dos dados</NavLink>
            <NavLink to="/sobre">Sobre</NavLink>
          </nav>
        </div>
      </header>
      <main id="conteudo" className="page" tabIndex={-1}>
        <Outlet />
      </main>
      <footer className="site-footer">
        <div className="site-footer-inner">
          <DataDate status={status.data} />
          <p>
            Fonte: <a href={status.data?.source ?? "https://dados.gov.pt"}>Contratos Públicos – Portal BASE – IMPIC</a>, em
            dados.gov.pt, em domínio público. Este projeto não está ligado ao IMPIC.
          </p>
        </div>
      </footer>
    </StatusContext.Provider>
  );
}

function DataDate({ status }: { status: StatusView | undefined }) {
  if (!status) return <p>A verificar a data dos dados…</p>;
  if (!status.lastSuccessfulRun) return <p>Os dados ainda não foram carregados.</p>;
  return (
    <p>
      Dados atualizados a <time dateTime={status.lastSuccessfulRun.finishedAt ?? undefined}>{formatDateTime(status.lastSuccessfulRun.finishedAt)}</time>,
      com {formatCount(status.contracts)} contratos de {status.years[0]?.year} a {status.years.at(-1)?.year}.
    </p>
  );
}
