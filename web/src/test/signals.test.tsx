import { screen, within } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import type { SignalSummary } from "../api";
import { renderAt, status } from "./render";

const summaries: SignalSummary[] = [
  {
    code: "direct_award_after_limit", evaluated: 1000, flagged: 50,
    byYear: [{ year: 2025, evaluated: 600, flagged: 30 }, { year: 2026, evaluated: 400, flagged: 20 }],
  },
  { code: "single_bid", evaluated: 0, flagged: 0, byYear: [] },
];

describe("signal pages", () => {
  it("lists each signal with its rate and says a signal is not evidence", async () => {
    renderAt("/sinais", { "/api/status": status, "/api/signals": summaries });

    const link = await screen.findByRole("link", { name: "Ajuste direto após o limite acumulado" });
    expect(link).toHaveAttribute("href", "/sinais/ajuste-direto-apos-limite");
    expect(screen.getByText(/50 de 1000 contratos analisados \(5 %\)/)).toBeInTheDocument();
    expect(screen.getByText(/0 de 0 contratos analisados \(—\)/)).toBeInTheDocument();
    expect(screen.getByText(/não é prova de irregularidade/)).toBeInTheDocument();
  });

  it("writes out the rule, the source and the limits, with the counts by year", async () => {
    renderAt("/sinais/ajuste-direto-apos-limite", { "/api/status": status, "/api/signals": summaries });

    expect(await screen.findByRole("heading", { level: 1, name: "Ajuste direto após o limite acumulado" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "O que a regra não vê" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Orientação Técnica 01/CCP/2018 do IMPIC" })).toHaveAttribute("href", expect.stringContaining("base.gov.pt"));
    expect(screen.getByText(/Decreto-Lei n\.º 177\/2026/)).toBeInTheDocument();

    const row = (await screen.findByRole("rowheader", { name: "2025" })).closest("tr")!;
    expect(within(row).getByRole("link", { name: "30" })).toHaveAttribute("href", "/?signal=direct_award_after_limit&from=2025-01-01&to=2025-12-31&sort=newest");
    expect(within(row).getByText("5 %")).toBeInTheDocument();
  });

  it("does not know other addresses", async () => {
    renderAt("/sinais/suspeitos", { "/api/status": status });
    expect(await screen.findByRole("heading", { level: 1 })).toHaveTextContent(/não existe|não encontrada/i);
  });
});
