import { useEffect } from "react";
import type { ApiError } from "../api";

export function Loading({ label = "A carregar…" }: { label?: string }) {
  return (
    <div role="status" aria-live="polite">
      <div className="loading-bar" />
      <p className="state">{label}</p>
    </div>
  );
}

export function ErrorState({ error, retry }: { error: ApiError; retry?: () => void }) {
  return (
    <div role="alert" className="state">
      <p className="state-error">{error.message}</p>
      {retry && error.status !== 404 && error.status !== 400 && (
        <button type="button" className="button button-quiet" onClick={retry}>Tentar de novo</button>
      )}
    </div>
  );
}

/** Sets the browser tab title. */
export function useTitle(title: string | undefined) {
  useEffect(() => {
    document.title = title ? `${title} · Radar de Contratos Públicos` : "Radar de Contratos Públicos";
  }, [title]);
}
