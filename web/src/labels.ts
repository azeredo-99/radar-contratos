// Words shown to people for the codes the data uses.

import divisions from "../../shared/cpv-divisions.json";

/** Short names for the CPV divisions (the first two digits of a CPV code), shared with the alert emails. */
export const cpvDivisions: Record<string, string> = divisions;

export function cpvDivisionName(code: string | null | undefined): string {
  if (!code) return "Sem CPV";
  return cpvDivisions[code.slice(0, 2)] ?? `Divisão ${code.slice(0, 2)}`;
}

/** What each data-quality code means, in Portuguese. The API sends the English definitions too. */
export const problemNames: Record<string, string> = {
  awardee_missing_nif: "Adjudicatário sem NIF",
  awardee_invalid_nif: "NIF de adjudicatário inválido",
  authority_invalid_nif: "NIF de entidade adjudicante inválido",
  no_awardee: "Sem adjudicatário",
  no_authority: "Sem entidade adjudicante",
  price_zero: "Preço zero",
  price_negative: "Preço negativo",
  price_missing: "Sem preço",
  invalid_date: "Data ilegível",
  unexpected_shape: "Campo com formato inesperado",
  text_repaired: "Texto com codificação reparada",
  text_lost: "Texto com um carácter perdido na origem",
  duplicate_id: "Contrato repetido no ficheiro",
  missing_id: "Registo sem identificador",
  not_an_object: "Elemento que não é um registo",
};

export const problemDefinitions: Record<string, string> = {
  awardee_missing_nif: "Um adjudicatário tem «-» ou nada em vez do número de contribuinte.",
  awardee_invalid_nif: "O NIF português de um adjudicatário falha o dígito de controlo.",
  authority_invalid_nif: "O NIF da entidade adjudicante falta ou falha o dígito de controlo.",
  no_awardee: "O contrato não indica nenhum adjudicatário.",
  no_authority: "O contrato não indica nenhuma entidade adjudicante.",
  price_zero: "O preço contratual é zero.",
  price_negative: "O preço contratual é negativo.",
  price_missing: "O contrato não tem preço.",
  invalid_date: "Uma data não pôde ser lida; o nome do campo vem depois dos dois pontos.",
  unexpected_shape: "Um campo tinha um tipo que o leitor não esperava; o nome do campo vem depois dos dois pontos.",
  text_repaired:
    "Um texto (objeto, descrição ou nome) vinha com a codificação errada, como «GonÃ§alo» ou um travessão ilegível, e foi reparado; o JSON original fica como foi publicado.",
  text_lost: "Um texto tem «�»: o carácter perdeu-se antes da publicação e não se pode recuperar.",
  duplicate_id: "O mesmo identificador de contrato aparece duas vezes no ficheiro; ficou o primeiro.",
  missing_id: "Um registo sem identificador de contrato utilizável; não foi carregado.",
  not_an_object: "Um elemento do ficheiro que não era um registo; não foi carregado.",
};

/** «invalid_date:dataCelebracaoContrato» → «Data ilegível (dataCelebracaoContrato)». */
export function problemName(code: string): string {
  const [kind = code, field] = code.split(":");
  const name = problemNames[kind] ?? kind;
  return field ? `${name} (${field})` : name;
}

export function problemDefinition(code: string): string | undefined {
  return problemDefinitions[code.split(":")[0] ?? code];
}

export const roleNames = { authority: "Entidade adjudicante", awardee: "Adjudicatário" } as const;

export const sortNames: Record<string, string> = {
  relevance: "Relevância",
  newest: "Mais recentes",
  oldest: "Mais antigos",
  priceHigh: "Preço mais alto",
  priceLow: "Preço mais baixo",
};

/** Field names of the published record, for the change history. */
export const fieldNames: Record<string, string> = {
  precoContratual: "Preço contratual",
  PrecoTotalEfetivo: "Preço total efetivo",
  precoBaseProcedimento: "Preço base",
  objectoContrato: "Objeto",
  descContrato: "Descrição",
  dataCelebracaoContrato: "Data de celebração",
  dataPublicacao: "Data de publicação",
  dataFechoContrato: "Data de fecho",
  prazoExecucao: "Prazo de execução",
  adjudicatarios: "Adjudicatários",
  adjudicante: "Entidade adjudicante",
  localExecucao: "Local de execução",
  estadoContrato: "Estado",
  CPV: "CPV",
  tipoprocedimento: "Tipo de procedimento",
};

export function countryName(code: string | null | undefined): string {
  if (!code || code === "PRT") return "Portugal";
  try {
    const iso2: Record<string, string> = { ESP: "ES", FRA: "FR", DEU: "DE", GBR: "GB", ITA: "IT", NLD: "NL", BEL: "BE", IRL: "IE", USA: "US", CHE: "CH", LUX: "LU", BRA: "BR", AGO: "AO", MOZ: "MZ" };
    const two = iso2[code];
    return two ? new Intl.DisplayNames("pt-PT", { type: "region" }).of(two) ?? code : code;
  } catch {
    return code;
  }
}

/** The signal names (RF-10). Each has a definition page at /sinais/{code}. */
export const signalNames: Record<string, string> = {
  direct_award_after_limit: "Ajuste direto após o limite acumulado",
  single_bid: "Concurso público com um só concorrente",
};

export const signalSlugs: Record<string, string> = {
  direct_award_after_limit: "ajuste-direto-apos-limite",
  single_bid: "concurso-um-concorrente",
};

export function signalHref(code: string): string {
  return `/sinais/${signalSlugs[code] ?? code}`;
}
