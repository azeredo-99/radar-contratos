import { render } from "@testing-library/react";
import { createMemoryRouter, RouterProvider } from "react-router";
import { vi } from "vitest";
import { routes } from "../routes";

/**
 * Renders the app at a URL, with fetch answered from a table of API paths.
 * Returns the paths the app asked for, in order, and the bodies it posted.
 */
export function renderAt(url: string, answers: Record<string, unknown | ((path: string) => Response)>) {
  const requested: string[] = [];
  const posted: { path: string; body: unknown }[] = [];
  vi.spyOn(globalThis, "fetch").mockImplementation(async (input, init) => {
    const path = String(input);
    requested.push(path);
    if (init?.method === "POST") posted.push({ path, body: JSON.parse(String(init.body)) });
    const key = Object.keys(answers).find((k) => (k.endsWith("*") ? path.startsWith(k.slice(0, -1)) : path === k));
    if (!key) return new Response(JSON.stringify({ title: "Not found" }), { status: 404 });
    const answer = answers[key];
    return typeof answer === "function" ? (answer as (p: string) => Response)(path) : Response.json(answer);
  });
  const router = createMemoryRouter(routes, { initialEntries: [url] });
  render(<RouterProvider router={router} />);
  return { requested, posted, router };
}

export const status = {
  lastRun: { id: 3, status: "succeeded", startedAt: "2026-12-21T04:00:00Z", finishedAt: "2026-12-21T04:18:00Z" },
  lastSuccessfulRun: { id: 3, status: "succeeded", startedAt: "2026-12-21T04:00:00Z", finishedAt: "2026-12-21T04:18:00Z" },
  contracts: 2318805,
  years: [{ year: 2012, contracts: 64783, loadedAt: "", sourceModifiedAt: null, sha1: "" }, { year: 2026, contracts: 236150, loadedAt: "", sourceModifiedAt: null, sha1: "" }],
  search: { indexedAt: "2026-12-21T04:20:00Z", documents: 2318805, indexedRunId: 3 },
  source: "https://dados.gov.pt/",
  alerts: true,
};
