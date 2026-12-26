// Words shown to people for the codes the data uses.

/** Short names for the CPV divisions (the first two digits of a CPV code). */
export const cpvDivisions: Record<string, string> = {
  "03": "Agricultura, pesca e silvicultura",
  "09": "Combustíveis e energia",
  "14": "Minerais e pedra",
  "15": "Alimentação e bebidas",
  "16": "Máquinas agrícolas",
  "18": "Vestuário e calçado",
  "19": "Couro, têxteis e plásticos",
  "22": "Impressos e publicações",
  "24": "Produtos químicos",
  "30": "Equipamento de escritório e informático",
  "31": "Equipamento elétrico e iluminação",
  "32": "Telecomunicações e audiovisual",
  "33": "Equipamento médico e medicamentos",
  "34": "Veículos e equipamento de transporte",
  "35": "Segurança, bombeiros e defesa",
  "37": "Desporto, jogos e instrumentos musicais",
  "38": "Equipamento de laboratório e precisão",
  "39": "Mobiliário e equipamento doméstico",
  "41": "Água",
  "42": "Máquinas industriais",
  "43": "Máquinas de construção e minas",
  "44": "Materiais de construção",
  "45": "Obras de construção",
  "48": "Software",
  "50": "Reparação e manutenção",
  "51": "Instalação de equipamento",
  "55": "Hotelaria, restauração e refeições",
  "60": "Transportes",
  "63": "Apoio aos transportes e viagens",
  "64": "Correios e telecomunicações",
  "65": "Eletricidade, gás e água (serviços)",
  "66": "Serviços financeiros e seguros",
  "70": "Imobiliário",
  "71": "Arquitetura, engenharia e inspeção",
  "72": "Serviços de informática",
  "73": "Investigação e desenvolvimento",
  "75": "Administração pública e defesa",
  "76": "Serviços para petróleo e gás",
  "77": "Serviços agrícolas e florestais",
  "79": "Serviços às empresas: jurídicos, consultoria, publicidade",
  "80": "Ensino e formação",
  "85": "Saúde e ação social",
  "90": "Resíduos, limpeza e ambiente",
  "92": "Cultura, desporto e lazer",
  "98": "Outros serviços",
};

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
