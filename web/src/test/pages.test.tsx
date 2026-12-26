import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it } from "vitest";
import type { ContractSearchResult, ContractView, EntityView } from "../api";
import { renderAt, status } from "./render";

const search: ContractSearchResult = {
  total: 2,
  totalValue: 259_000,
  page: 1,
  pageSize: 20,
  hits: [
    {
      id: 2, object: "Reparação de estradas municipais", procedureType: "Concurso público", mainCpv: "45233140-2",
      signedOn: "2025-06-10", price: 250_000, municipalities: ["Maia"],
      authorities: [{ entityId: 1, name: "Câmara Municipal de Exemplo" }],
      awardees: [{ entityId: 2, name: "Construções Exemplo, S.A." }],
      highlights: ["Pavimentação da <mark>rede</mark> viária"],
      signals: ["single_bid"],
    },
    {
      id: 3, object: "Consultoria jurídica", procedureType: "Ajuste Direto Regime Geral", mainCpv: "79100000-5",
      signedOn: "2026-02-23", price: 9_000, municipalities: [], authorities: [{ entityId: 1, name: "Câmara Municipal de Exemplo" }],
      awardees: [], highlights: [], signals: [],
    },
  ],
  facets: {
    procedureType: [{ value: "Concurso público", count: 1 }, { value: "Ajuste Direto Regime Geral", count: 1 }],
    district: [{ value: "Porto", count: 1 }, { value: "Braga", count: 1 }],
    cpvDivision: [{ value: "45", count: 1 }, { value: "79", count: 1 }],
    year: [{ value: "2026", count: 1 }, { value: "2025", count: 1 }],
    signal: [{ value: "single_bid", count: 1 }],
  },
};

describe("search page", () => {
  it("sends the URL's search to the API and lists the results", async () => {
    const { requested } = renderAt("/?q=rede&district=Porto", { "/api/status": status, "/api/contracts?*": search });

    expect(await screen.findByRole("link", { name: "Reparação de estradas municipais" })).toHaveAttribute("href", "/contratos/2");
    expect(requested).toContain("/api/contracts?q=rede&district=Porto");
    expect(screen.getByText("2 contratos")).toBeInTheDocument();
    expect(screen.getByText("rede").tagName).toBe("MARK");
    expect(screen.getByRole("link", { name: "Construções Exemplo, S.A." })).toHaveAttribute("href", "/entidades/2");
    expect(screen.getByText("adjudicatário não pesquisável")).toBeInTheDocument();
  });

  it("filters by a facet and goes back to the first page", async () => {
    const { requested, router } = renderAt("/?q=rede&page=3", { "/api/status": status, "/api/contracts?*": search });
    const districts = (await screen.findByRole("heading", { name: "Distrito" })).parentElement!;

    await userEvent.click(within(districts).getByRole("button", { name: /Braga/ }));

    await waitFor(() => expect(requested.at(-1)).toBe("/api/contracts?q=rede&district=Braga"));
    expect(router.state.location.search).toBe("?q=rede&district=Braga");
    expect(screen.getByRole("button", { name: "Remover filtro Distrito" })).toBeInTheDocument();
  });

  it("explains an invalid search in Portuguese", async () => {
    renderAt("/?pageSize=500", {
      "/api/status": status,
      "/api/contracts?*": () => Response.json({ title: "One or more validation errors occurred.", errors: { pageSize: ["The page size goes from 1 to 50."] } }, { status: 400 }),
    });

    expect(await screen.findByText("O número de resultados por página vai de 1 a 50.")).toBeInTheDocument();
  });

  it("shows when the data was last updated, on every page", async () => {
    renderAt("/sobre", { "/api/status": status });

    const paragraph = (pattern: RegExp) => (_: string, element: Element | null) =>
      element?.tagName === "P" && pattern.test(element.textContent ?? "");
    const date = await screen.findByText(paragraph(/^Dados atualizados a 21 de dezembro de 2026 às 04:18/));
    expect(date).toHaveTextContent(/2\s318\s805 contratos de 2012 a 2026/);
  });
});

const contract: ContractView = {
  id: 3, object: "Consultoria jurídica", description: "Apoio jurídico ao executivo", procedureType: "Ajuste Direto Regime Geral",
  contractTypes: ["Aquisição de serviços"], publishedOn: "2026-03-02", signedOn: "2026-02-23", awardDecidedOn: null, closedOn: null,
  price: 4500, basePrice: 10000, effectivePrice: 0, executionDays: 81, mainCpv: "79100000-5", cpvCodes: ["79100000-5"],
  places: ["Portugal, Braga, Barcelos"], regime: null, legalBasis: null, centralised: false, status: null, problems: ["price_zero"],
  missingFromLatestFile: false,
  authorities: [{ role: "authority", name: "Câmara Municipal de Exemplo", nif: "600000010", country: "PRT", isIndividual: false, entityId: 1, entityName: "Câmara Municipal de Exemplo" }],
  awardees: [{ role: "awardee", name: "Maria Individual Exemplo", nif: null, country: "PRT", isIndividual: true, entityId: null, entityName: null }],
  changes: [{ runId: 2, field: "precoContratual", oldValue: 5000, newValue: 4500 }],
  published: { idcontrato: "3" },
  sourceUrl: "https://www.base.gov.pt/Base4/pt/detalhe/?type=contratos&id=3",
  signals: [{ code: "direct_award_after_limit", details: { article: 20, limit: 20000, priorTotal: 21000, priorCount: 2, fromYear: 2024, priorContracts: [8, 5] } }],
};

describe("contract page", () => {
  it("shows an individual's name as published, without a page or a tax number", async () => {
    renderAt("/contratos/3", { "/api/status": status, "/api/contracts/3": contract });

    expect(await screen.findByRole("heading", { level: 1, name: "Consultoria jurídica" })).toBeInTheDocument();
    expect(screen.getByText("Maria Individual Exemplo")).not.toHaveAttribute("href");
    expect(screen.queryByRole("link", { name: "Maria Individual Exemplo" })).toBeNull();
    expect(screen.getByText(/Pessoa singular ou sem NIF válido/)).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Ver este contrato no Portal BASE" })).toHaveAttribute("href", contract.sourceUrl);
  });

  it("lists the fields that changed and the data problems", async () => {
    renderAt("/contratos/3", { "/api/status": status, "/api/contracts/3": contract });

    const row = (await screen.findByRole("cell", { name: "Preço contratual" })).closest("tr")!;
    expect(within(row).getByText("5000")).toBeInTheDocument();
    expect(within(row).getByText("4500")).toBeInTheDocument();
    expect(screen.getByText("Preço zero")).toBeInTheDocument();
  });

  it("says when a contract does not exist", async () => {
    renderAt("/contratos/999", { "/api/status": status });

    expect(await screen.findByRole("alert")).toHaveTextContent("Não encontrado.");
  });
});

const entity: EntityView = {
  id: 1, name: "Câmara Municipal de Exemplo", country: "PRT", identifier: "600000010", nameCount: 2,
  names: [{ name: "Câmara Municipal de Exemplo", contracts: 3, firstSignedOn: null, lastSignedOn: null }, { name: "CM Exemplo", contracts: 1, firstSignedOn: null, lastSignedOn: null }],
  asAuthority: { contracts: 4, value: 264_700 }, asAwardee: { contracts: 0, value: 0 },
  firstSignedOn: "2023-06-10", lastSignedOn: "2026-02-23",
  byYear: [{ role: "authority", year: 2023, contracts: 1, value: 250_000 }, { role: "authority", year: 2026, contracts: 3, value: 14_700 }],
  byProcedure: [{ role: "authority", procedureType: "Concurso público", contracts: 1, value: 250_000 }],
  byCpvDivision: [{ role: "authority", cpvDivision: "45", contracts: 1, value: 250_000 }],
  topAwardees: [{ entityId: 2, name: "Construções Exemplo, S.A.", contracts: 1, value: 250_000 }],
  topAuthorities: [],
  signals: [{ role: "authority", signal: "single_bid", contracts: 1 }],
};

describe("entity page", () => {
  it("shows totals, every spelling, and the years in a table on request", async () => {
    renderAt("/entidades/1", { "/api/status": status, "/api/entities/1": entity });

    expect(await screen.findByRole("heading", { level: 1, name: "Câmara Municipal de Exemplo" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "ver contratos" })).toHaveAttribute("href", "/?authority=1");
    expect(screen.getByText("CM Exemplo")).toBeInTheDocument();

    const chart = screen.getByRole("heading", { name: "Valor dos contratos por ano de celebração" }).closest("figure")!;
    await userEvent.click(within(chart).getByRole("button", { name: "Ver tabela" }));
    // The years without contracts are shown as zero, not skipped.
    const rows = within(chart).getAllByRole("row").slice(1).map((r) => r.textContent?.slice(0, 4));
    expect(rows).toEqual(["2023", "2024", "2025", "2026"]);
  });
});

describe("entity search", () => {
  it("asks for three characters before searching", async () => {
    const { requested } = renderAt("/entidades?q=ca", { "/api/status": status });

    expect(await screen.findByText("Escreva pelo menos 3 letras do nome ou o NIF.")).toBeInTheDocument();
    expect(requested.some((p) => p.startsWith("/api/entities"))).toBe(false);
  });
});

describe("signals in the other pages", () => {
  it("marks a result with its signal and lets the search filter by it", async () => {
    const user = userEvent.setup();
    const { router } = renderAt("/?q=rede", { "/api/status": status, "/api/contracts?*": search });

    const result = (await screen.findByRole("link", { name: "Reparação de estradas municipais" })).closest("li")!;
    expect(within(result).getByRole("link", { name: "Concurso público com um só concorrente" })).toHaveAttribute("href", "/sinais/concurso-um-concorrente");

    const filters = screen.getByRole("complementary", { name: "Filtros" });
    await user.click(within(filters).getByRole("button", { name: /Concurso público com um só concorrente/ }));
    expect(router.state.location.search).toBe("?q=rede&signal=single_bid");
    expect(await screen.findByRole("list", { name: "Filtros ativos" })).toHaveTextContent("Sinal: Concurso público com um só concorrente");
  });

  it("states the facts behind a signal on the contract page, with the earlier contracts", async () => {
    renderAt("/contratos/3", { "/api/status": status, "/api/contracts/3": contract });

    const section = (await screen.findByRole("heading", { name: "Sinais" })).closest("section")!;
    expect(section).toHaveTextContent(/2 contratos por ajuste direto pelo valor \(bens e serviços, artigo 20\.º\),\s*desde 2024, no total de 21\s000,00\s€/);
    expect(within(section).getByRole("link", { name: "n.º 8" })).toHaveAttribute("href", "/contratos/8");
    expect(section).toHaveTextContent(/não é prova de irregularidade/);
  });

  it("counts an entity's contracts with each signal and links to them", async () => {
    renderAt("/entidades/1", { "/api/status": status, "/api/entities/1": entity });

    const section = (await screen.findByRole("heading", { name: "Sinais nos contratos" })).closest("section")!;
    expect(section).toHaveTextContent("1 contrato em que é entidade adjudicante");
    expect(within(section).getByRole("link", { name: "ver estes contratos" })).toHaveAttribute("href", "/?authority=1&signal=single_bid&sort=newest");
  });
});
