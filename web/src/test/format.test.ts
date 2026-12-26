import { describe, expect, it } from "vitest";
import { searchQuery } from "../api";
import { niceTicks } from "../components/Charts";
import { formatDate, formatEurosShort, highlightParts } from "../format";
import { cpvDivisionName, problemName } from "../labels";

// Intl puts a narrow no-break space in Portuguese numbers; compare with plain spaces.
const plain = (s: string) => s.replace(/[\u00a0\u202f]/g, " ");

describe("formatEurosShort", () => {
  it.each([
    [950, "950 €"],
    [9000, "9000 €"],
    [45_200, "45,2 mil €"],
    [1_300_000, "1,3 M€"],
    [2_251_475_239.27, "2,25 mil M€"],
    [-215, "-215 €"],
  ])("%d is %s", (value, expected) => {
    expect(plain(formatEurosShort(value))).toBe(expected);
  });
});

describe("formatDate", () => {
  it("reads calendar days without moving them to another time zone", () => {
    expect(formatDate("2026-02-23")).toBe("23 de fevereiro de 2026");
    expect(formatDate(null)).toBe("—");
  });
});

describe("highlightParts", () => {
  it("splits marked words from plain text", () => {
    expect(highlightParts("Fornecimento de <mark>refeições</mark> <mark>escolares</mark>")).toEqual([
      { text: "Fornecimento de ", marked: false },
      { text: "refeições", marked: true },
      { text: " ", marked: false },
      { text: "escolares", marked: true },
    ]);
  });

  it("keeps any other markup as text, never as HTML", () => {
    const parts = highlightParts('<img src=x onerror="alert(1)"> <mark>obra</mark>');
    expect(parts[0]).toEqual({ text: '<img src=x onerror="alert(1)"> ', marked: false });
  });
});

describe("searchQuery", () => {
  it("keeps the known non-empty parameters in a fixed order", () => {
    const params = new URLSearchParams("page=2&q=limpeza&utm_source=x&district=&cpv=45");
    expect(searchQuery(params)).toBe("q=limpeza&cpv=45&page=2");
  });
});

describe("niceTicks", () => {
  it("starts at zero and covers the maximum with round steps", () => {
    expect(niceTicks(143)).toEqual([0, 50, 100, 150]);
    expect(niceTicks(2_250_000)).toEqual([0, 1_000_000, 2_000_000, 3_000_000]);
    expect(niceTicks(0)).toEqual([0, 1]);
  });
});

describe("labels", () => {
  it("names CPV divisions and problems", () => {
    expect(cpvDivisionName("45233140-2")).toBe("Obras de construção");
    expect(cpvDivisionName("99")).toBe("Divisão 99");
    expect(problemName("invalid_date:dataCelebracaoContrato")).toBe("Data ilegível (dataCelebracaoContrato)");
  });
});
