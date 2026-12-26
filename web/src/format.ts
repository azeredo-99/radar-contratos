// Numbers, money and dates the way they are written in Portugal.

const whole = new Intl.NumberFormat("pt-PT", { maximumFractionDigits: 0 });
const oneDecimal = new Intl.NumberFormat("pt-PT", { maximumFractionDigits: 1 });
const twoDecimals = new Intl.NumberFormat("pt-PT", { maximumFractionDigits: 2 });
const euros = new Intl.NumberFormat("pt-PT", { style: "currency", currency: "EUR" });
const dates = new Intl.DateTimeFormat("pt-PT", { day: "numeric", month: "long", year: "numeric", timeZone: "UTC" });
const shortDates = new Intl.DateTimeFormat("pt-PT", { day: "2-digit", month: "2-digit", year: "numeric", timeZone: "UTC" });
const dateTimes = new Intl.DateTimeFormat("pt-PT", { dateStyle: "long", timeStyle: "short", timeZone: "Europe/Lisbon" });

export function formatCount(value: number): string {
  return whole.format(value);
}

/** The exact amount, with cents: «9 000,00 €». */
export function formatEuros(value: number | null | undefined): string {
  return value == null ? "—" : euros.format(value);
}

/**
 * A short amount for summaries and charts: «45,2 mil €», «1,3 M€», «2,25 mil M€».
 * The exact amount always goes in a title or a table next to it.
 */
export function formatEurosShort(value: number): string {
  const sign = value < 0 ? "-" : "";
  const size = Math.abs(value);
  if (size >= 1e9) return `${sign}${twoDecimals.format(size / 1e9)} mil M€`;
  if (size >= 1e6) return `${sign}${oneDecimal.format(size / 1e6)} M€`;
  if (size >= 1e4) return `${sign}${oneDecimal.format(size / 1e3)} mil €`;
  return `${sign}${whole.format(size)} €`;
}

/** «23 de fevereiro de 2026». Dates from the API are calendar days, without a time zone. */
export function formatDate(value: string | null | undefined): string {
  return value ? dates.format(new Date(`${value.slice(0, 10)}T00:00:00Z`)) : "—";
}

/** «23/02/2026», for tables. */
export function formatShortDate(value: string | null | undefined): string {
  return value ? shortDates.format(new Date(`${value.slice(0, 10)}T00:00:00Z`)) : "—";
}

/** A moment in time, shown in Lisbon time: «26 de dezembro de 2026 às 17:10». */
export function formatDateTime(value: string | null | undefined): string {
  return value ? dateTimes.format(new Date(value)) : "—";
}

export function plural(count: number, one: string, many: string): string {
  return `${formatCount(count)} ${count === 1 ? one : many}`;
}

/**
 * Splits an Elasticsearch highlight into plain and marked parts, so React renders it as text.
 * The highlight is never inserted as HTML: the contract text is whatever the publisher wrote.
 */
export function highlightParts(fragment: string): { text: string; marked: boolean }[] {
  const parts: { text: string; marked: boolean }[] = [];
  const pattern = /<mark>(.*?)<\/mark>/gs;
  let last = 0;
  for (const match of fragment.matchAll(pattern)) {
    if (match.index > last) parts.push({ text: fragment.slice(last, match.index), marked: false });
    parts.push({ text: match[1] ?? "", marked: true });
    last = match.index + match[0].length;
  }
  if (last < fragment.length) parts.push({ text: fragment.slice(last), marked: false });
  return parts;
}
