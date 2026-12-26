import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import type { AlertView, ContractSearchResult } from "../api";
import { renderAt, status } from "./render";

const empty: ContractSearchResult = {
  total: 0, totalValue: 0, page: 1, pageSize: 20, hits: [],
  facets: { procedureType: [], district: [], cpvDivision: [], year: [], signal: [] },
};

const alert: AlertView = {
  id: 7, email: "a•••@exemplo.pt", query: "q=limpeza&district=Braga", description: "«limpeza» · Braga",
  confirmed: true, createdAt: "2026-12-20T10:00:00Z", confirmedAt: "2026-12-20T10:05:00Z",
};

const problem = (status: number, errors: Record<string, string[]> = {}) => () =>
  Response.json({ title: "Problem", errors }, { status });

describe("alert form", () => {
  it("asks for an alert with the search's filters only, and says to confirm it", async () => {
    const { posted } = renderAt("/?district=Braga&q=limpeza&sort=newest&page=2", {
      "/api/status": status, "/api/contracts*": empty, "/api/alerts": () => new Response(null, { status: 202 }),
    });

    await userEvent.click(await screen.findByRole("button", { name: "Receber por email os contratos novos desta pesquisa" }));
    await userEvent.type(screen.getByLabelText("Email para os alertas"), " ana@exemplo.pt ");
    await userEvent.click(screen.getByRole("button", { name: "Criar alerta" }));

    expect(await screen.findByText(/Falta confirmar/)).toBeInTheDocument();
    expect(posted).toEqual([{ path: "/api/alerts", body: { email: "ana@exemplo.pt", query: "q=limpeza&district=Braga" } }]);
  });

  it("explains a wrong address and the limit in Portuguese", async () => {
    let answer = problem(400, { email: ["bad"] });
    renderAt("/?q=limpeza", { "/api/status": status, "/api/contracts*": empty, "/api/alerts": () => answer() });

    await userEvent.click(await screen.findByRole("button", { name: /Receber por email/ }));
    await userEvent.type(screen.getByLabelText("Email para os alertas"), "ana");
    await userEvent.click(screen.getByRole("button", { name: "Criar alerta" }));
    expect(await screen.findByRole("alert")).toHaveTextContent("Escreva um endereço de email válido");
    expect(screen.getByLabelText("Email para os alertas")).toHaveAttribute("aria-invalid", "true");

    answer = problem(400, { limit: ["too many"] });
    await userEvent.click(screen.getByRole("button", { name: "Criar alerta" }));
    await waitFor(() => expect(screen.getByRole("alert")).toHaveTextContent("número máximo de alertas"));
  });

  it("is not offered without filters, or when the server has no alerts", async () => {
    renderAt("/?sort=newest", { "/api/status": status, "/api/contracts*": empty });
    expect(await screen.findByText("Nenhum contrato corresponde a esta pesquisa.")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Receber por email/ })).not.toBeInTheDocument();
  });

  it("is not offered when alerts are off", async () => {
    renderAt("/?q=limpeza", { "/api/status": { ...status, alerts: false }, "/api/contracts*": empty });
    expect(await screen.findByText("Nenhum contrato corresponde a esta pesquisa.")).toBeInTheDocument();
    await waitFor(() => expect(screen.getByText(/Dados atualizados/)).toBeInTheDocument());
    expect(screen.queryByRole("button", { name: /Receber por email/ })).not.toBeInTheDocument();
  });
});

describe("alert pages", () => {
  it("confirms with the token after # and shows the search", async () => {
    const { posted } = renderAt("/alertas/confirmar#abc-123_x", { "/api/status": status, "/api/alerts/confirm": alert });

    expect(await screen.findByText(/Alerta confirmado/)).toBeInTheDocument();
    expect(screen.getByText("«limpeza» · Braga")).toBeInTheDocument();
    expect(posted).toEqual([{ path: "/api/alerts/confirm", body: { token: "abc-123_x" } }]);
  });

  it("explains a link that no longer works", async () => {
    renderAt("/alertas/confirmar#old", { "/api/status": status, "/api/alerts/confirm": problem(404) });
    expect(await screen.findByText("Não foi possível confirmar o alerta com esta ligação.")).toBeInTheDocument();
  });

  it("does not call the API without a token", async () => {
    const { posted } = renderAt("/alertas/gerir", { "/api/status": status });
    expect(await screen.findByText("Não foi possível abrir o alerta com esta ligação.")).toBeInTheDocument();
    expect(posted).toEqual([]);
  });

  it("shows an alert and cancels it", async () => {
    const { posted } = renderAt("/alertas/gerir#7.sig", {
      "/api/status": status, "/api/alerts/manage": alert, "/api/alerts/cancel": () => new Response(null, { status: 204 }),
    });

    expect(await screen.findByText("a•••@exemplo.pt")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Contratos desta pesquisa/ })).toHaveAttribute("href", "/?q=limpeza&district=Braga&sort=newest");
    await userEvent.click(screen.getByRole("button", { name: "Cancelar este alerta" }));

    expect(await screen.findByText(/Alerta cancelado/)).toBeInTheDocument();
    expect(posted.map((p) => p.path)).toEqual(["/api/alerts/manage", "/api/alerts/cancel"]);
  });
});
