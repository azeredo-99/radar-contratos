import { useEffect, useRef, useState } from "react";
import { Link, useLocation } from "react-router";
import { ApiError, postJson, type AlertView } from "../api";
import { formatDate } from "../format";
import { ErrorState, Loading, useTitle } from "../components/States";

// The token travels after «#» in the links of the emails, so it never reaches server logs or
// other sites (browsers don't send the fragment). The page reads it and posts it to the API.
function useToken(): string {
  return decodeURIComponent(useLocation().hash.replace(/^#/, ""));
}

type Load =
  | { state: "loading" }
  | { state: "done"; alert: AlertView }
  | { state: "cancelled" }
  | { state: "error"; error: ApiError };

function usePost(path: string, token: string): [Load, (load: Load) => void] {
  const [load, setLoad] = useState<Load>({ state: "loading" });
  // A confirmation works once: in development React runs effects twice, so post only once.
  const posted = useRef<string | null>(null);

  useEffect(() => {
    if (posted.current === token) return;
    posted.current = token;
    if (!token) {
      setLoad({ state: "error", error: new ApiError(404, "") });
      return;
    }
    postJson<AlertView>(path, { token })
      .then((alert) => setLoad({ state: "done", alert }))
      .catch((error: unknown) => setLoad({ state: "error", error: error instanceof ApiError ? error : new ApiError(0, "Não foi possível contactar o servidor.") }));
  }, [path, token]);

  return [load, setLoad];
}

export function AlertConfirmPage() {
  useTitle("Confirmar alerta");
  const [load] = usePost("/api/alerts/confirm", useToken());

  return (
    <article className="prose">
      <header className="page-head"><h1>Confirmar alerta</h1></header>
      {load.state === "loading" && <Loading label="A confirmar…" />}
      {load.state === "error" && (load.error.status === 404 ? <NotValid action="confirmar" /> : <ErrorState error={load.error} />)}
      {load.state === "done" && (
        <>
          <p className="lede">Alerta confirmado. Depois de cada atualização semanal dos dados, recebe em {load.alert.email} os
            contratos novos desta pesquisa, se houver.</p>
          <AlertFacts alert={load.alert} />
          <p className="small secondary">Cada email tem uma ligação para ver ou cancelar o alerta.</p>
        </>
      )}
    </article>
  );
}

export function AlertManagePage() {
  useTitle("O seu alerta");
  const token = useToken();
  const [load, setLoad] = usePost("/api/alerts/manage", token);
  const [cancelling, setCancelling] = useState(false);
  const [cancelError, setCancelError] = useState<string | null>(null);

  const cancel = async () => {
    setCancelling(true);
    setCancelError(null);
    try {
      await postJson("/api/alerts/cancel", { token });
      setLoad({ state: "cancelled" });
    } catch (error) {
      setCancelError(error instanceof ApiError ? error.message : "Não foi possível cancelar o alerta.");
    } finally {
      setCancelling(false);
    }
  };

  return (
    <article className="prose">
      <header className="page-head"><h1>O seu alerta</h1></header>
      {load.state === "loading" && <Loading />}
      {load.state === "error" && (load.error.status === 404 ? <NotValid action="abrir" /> : <ErrorState error={load.error} />)}
      {load.state === "cancelled" && (
        <p className="lede" role="status">Alerta cancelado. Apagámos o alerta e o endereço de email; não recebe mais emails dele.</p>
      )}
      {load.state === "done" && (
        <>
          <AlertFacts alert={load.alert} />
          <button type="button" className="button" onClick={cancel} disabled={cancelling}>
            {cancelling ? "A cancelar…" : "Cancelar este alerta"}
          </button>
          {cancelError && <p className="state-error" role="alert">{cancelError}</p>}
        </>
      )}
    </article>
  );
}

function AlertFacts({ alert }: { alert: AlertView }) {
  return (
    <dl className="facts alert-facts">
      <div><dt>Pesquisa</dt><dd>{alert.description}</dd></div>
      <div><dt>Email</dt><dd>{alert.email}</dd></div>
      <div><dt>Criado</dt><dd>{formatDate(alert.createdAt.slice(0, 10))}</dd></div>
      <div><dt>Estado</dt><dd>{alert.confirmed ? "Confirmado" : "À espera de confirmação"}</dd></div>
      <div><dt>Ver a pesquisa</dt><dd><Link to={`/?${alert.query}&sort=newest`}>Contratos desta pesquisa, os mais recentes primeiro</Link></dd></div>
    </dl>
  );
}

function NotValid({ action }: { action: string }) {
  return (
    <div className="state" role="alert">
      <p className="state-error">Não foi possível {action} o alerta com esta ligação.</p>
      <p className="small">A ligação pode estar incompleta, ter expirado (as de confirmação valem 7 dias) ou o alerta já ter
        sido confirmado ou cancelado. Pode sempre <Link to="/">criar um alerta novo</Link> a partir de uma pesquisa.</p>
    </div>
  );
}
