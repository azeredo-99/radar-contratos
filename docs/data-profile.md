# Data profile: Portal BASE yearly files

Measured on 26 December 2026 with `tools/profile/profile_year.py` and `tools/profile/missing_nifs.py`, on two of the fifteen yearly files. Every number below comes from those two runs. Numbers for the other years are not measured yet.

## Source

| | |
|---|---|
| Publisher | IMPIC — Instituto dos Mercados Públicos, do Imobiliário e da Construção |
| Dataset | «Contratos Públicos - Portal Base - IMPIC - Contratos de 2012 a 2026», on dados.gov.pt |
| Licence | Declared as «Outra (Domínio Público)» |
| Update | Weekly. The ZIP files were last replaced on 20 December 2026; the XLSX copies on 6 December 2026 |
| Files | One ZIP per year, 2012 to 2026, from 16.0 MB (2012) to 77.3 MB (2025), about 860 MB in total |
| Inside each ZIP | One JSON file: a single array of contract objects (162.5 MB for 2012, 692.3 MB for 2026) |
| Change detection | Each resource has a stable link (`/api/1/datasets/r/<id>`) and a SHA-1 checksum in the dataset API |

The OCDS version of the same data on dados.gov.pt was last updated in October 2022, so it is not used.

## Size

| File | Contracts | Procedures | Repeated `idcontrato` |
|---|---|---|---|
| 2012 | 64,783 | 62,044 | 0 |
| 2026 (to 20 Dec) | 236,150 | not counted | 0 |

No `idcontrato` appears in both files. The first full load (26 December 2026) read **2,318,805 contracts** across the fifteen files, with no repeated or unreadable ones.

## Which year a contract is filed under

The file year matches the year the contract was **signed** (`dataCelebracaoContrato`): every dated contract in the 2012 file was signed in 2012. The **publication** date on the portal can be years later: in the 2012 file, 8,846 contracts were published in 2013 and some as late as 2024.

**Consequence:** old files still change. The 2012 file was replaced on 20 December 2026. The ingestion has to check every year's checksum each week, not only the current year.

## Structure

Flat fields plus nested lists:

- `adjudicante`: list of contracting authorities (usually one).
- `adjudicatarios`: list of awardees. 2026: one awardee in 235,333 contracts, two to five in 793, none in 24.
- `CPV`: list of `{cpvID, cpvdescricao, cpvValor, CPVObjeto}`, with `CPVObjeto` = «Principal» for the main code.
- `Lotes`: list of lots. 2026: one lot in 209,485 contracts, more than one in 26,665.
- `localExecucao`: list of strings such as «Portugal, Coimbra, Coimbra» (country, district, municipality). Some have only one or two parts.
- `concorrentes`: a list in 98,580 of the 2026 contracts, null in the rest.
- `tipoContrato`: list; a contract can have several types.

## Data quality

### Entity names

The same NIF appears under many spellings, so names cannot identify an entity:

| File | Entities with a NIF | 1 spelling | 2 | 3–5 | 6 or more |
|---|---|---|---|---|---|
| 2012 | 19,242 | 12,491 | 2,961 | 2,421 | 1,369 |
| 2026 | 36,337 | 29,337 | 4,063 | 2,235 | 702 |

Worst cases: one IT company has 158 spellings in 2012; MEO has 60 in 2026, including one with a «1 - » prefix.

### NIFs

Checked with the Portuguese check-digit rule.

| File | Contracting authorities | Awardees |
|---|---|---|
| 2012 | 65,470 valid, 34 invalid | 61,930 valid, 5,406 invalid, 1,304 foreign |
| 2026 | 236,151 valid | 209,317 valid, 6,340 foreign, 22,365 invalid |

In 2026, 28,704 awardee entries have «-» instead of a NIF. They include foreign companies and **people's full names**. Only one entry had a NIF in another wrong format.

### Prices

| | 2012 | 2026 |
|---|---|---|
| `precoContratual` zero or empty | 150 | 454 |
| `precoContratual` negative | 8 | 2 |
| `precoBaseProcedimento` zero or empty | 5,728 | 4,365 |
| `PrecoTotalEfetivo` zero or empty | 28,627 (44%) | 215,813 (91%) |
| Median contract price | €10,800 | €12,000 |
| 99th percentile | €804,106 | €1,033,430 |
| Largest | €37.5 million | €168.3 million |

`PrecoTotalEfetivo` is only filled when a contract is closed, so it cannot stand in for the contract price.

### Text encoding

Measured on every file (2012–2026, 2.3 million contracts, 4.4 million party entries) before any cleaning:

| Problem | Objects | Descriptions | Party names |
|---|---|---|---|
| C1 control characters (U+0080–U+009F) | 13,506 | 6,841 | 311 |
| UTF-8 read as Latin-1 («GonÃ§alo», «vÃ¡rio») | 33 | 6 | 369 |
| «�» (U+FFFD): character lost before publication | 0 | 0 | 5 |
| Other control characters | 23 | 19 | 54 |
| No-break, narrow and zero-width spaces | 630 | 421 | 2,232 |
| Line breaks or tabs | 39,424 | 29,085 | 318 |
| Double spaces | 71,457 | 57,087 | 23,438 |

The C1 characters are Windows-1252 punctuation read as Latin-1: U+0096 (12,094 times in objects) is an en dash, U+0093 and U+0094 are quotes. Some names were encoded twice («MourÃƒÂ£o»). The other control characters mostly stand for a lost hyphen («Bem␀Estar», «Maxilo␀Facial»), sometimes for a hyphenation break («inte␀grada»).

The parser cleans these fields (`TextCleaner`) and keeps the raw JSON as published. A repair is recorded as the data-quality problem `text_repaired`, and a lost character as `text_lost`. Results are under [What the cleaning changed](#what-the-cleaning-changed).

### Empty fields

Always or almost always empty in 2012: `linkPecasProc`, `NUTs`, `TipoMEC`, `estadoContrato`, `justifNReducEscrContrato`, `numAcordoQuadro`, `Observacoes`. The model keeps them as raw data but builds nothing on them.

### What the cleaning changed

Re-read of every file with parser version 3, on 28 December 2026, from the ZIPs already downloaded:

- All 2,318,805 contracts were re-read; none counted as changed, and nothing was written to `contract_changes`.
- Every count in the table above is now 0. The exception is the 5 party names with «�», which are kept and marked `text_lost`.
- 14,249 contracts are marked `text_repaired`.
- Entity spellings went from 381,623 to 379,757: 1,866 spellings differed only in spacing or encoding. The number of entities did not change (104,185).
- Signals did not change.
- Each year took 30–115 s to re-read. Rebuilding the entities took 6 minutes, and the whole run used 230 MB at its peak.

What it cannot fix: where the publisher had already replaced a character with a literal «?» («PNEUMOLOGIA ? HOSPITAL» in one description). A real question mark cannot be told apart from a lost character, so those stay as published.

## Procedures in 2026

| Procedure | Contracts |
|---|---|
| Ajuste Direto Regime Geral | 102,731 |
| Concurso público | 36,620 |
| Consulta Prévia | 35,788 |
| Ao abrigo de acordo-quadro (art. 259.º) | 33,271 |
| Contratação excluída II | 18,430 |
| Ao abrigo de acordo-quadro (art. 258.º) | 5,919 |

The `regime` field changes over time: the 2026 file already has 10,141 contracts under «DL n.º 177/2026, de 04/09». Labels must be stored as published, not mapped to a fixed list.

## What this changes in the design

1. **Ingestion re-checks all years weekly** and upserts by `idcontrato`. See ADR-0002.
2. **Entities are keyed by NIF**, with a canonical display name chosen from the spellings. See ADR-0003.
3. **Awardees without a valid NIF are kept but never merged**, and people are protected. See ADR-0004.
4. **Each JSON file is read as a stream:** the 2026 file is 692 MB uncompressed.
5. **The contract price is `precoContratual`.** Zero and negative values are flagged in the data-quality report, not hidden.

## Still to measure

- The first digit of awardee NIFs (1, 2, 3 and 45 are individuals), to size the privacy rule.
- Field-level profiles of the other thirteen years. They all loaded with the same parser, with no unreadable dates or rejected records.
- How often the same `idcontrato` changes between weekly versions, and which fields change.
