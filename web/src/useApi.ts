import { useCallback, useEffect, useState } from "react";
import { ApiError, getJson } from "./api";

export type Loadable<T> =
  | { state: "loading"; data?: T }
  | { state: "ready"; data: T }
  | { state: "error"; error: ApiError; data?: T };

/**
 * Fetches a path and refetches when it changes. A newer request cancels the older one, so a
 * slow answer never replaces a newer one. The previous data stays visible while loading.
 */
export function useApi<T>(path: string | null): Loadable<T> & { retry: () => void } {
  const [result, setResult] = useState<Loadable<T>>({ state: "loading" });
  const [attempt, setAttempt] = useState(0);

  useEffect(() => {
    if (path === null) return;
    const controller = new AbortController();
    setResult((previous) => ({ state: "loading", data: previous.data }));
    getJson<T>(path, controller.signal).then(
      (data) => setResult({ state: "ready", data }),
      (error: unknown) => {
        if ((error as Error).name === "AbortError") return;
        const apiError = error instanceof ApiError ? error : new ApiError(0, "Erro inesperado.");
        setResult((previous) => ({ state: "error", error: apiError, data: previous.data }));
      },
    );
    return () => controller.abort();
  }, [path, attempt]);

  const retry = useCallback(() => setAttempt((n) => n + 1), []);
  return { ...result, retry };
}
