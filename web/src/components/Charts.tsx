import { useEffect, useId, useMemo, useRef, useState } from "react";

/*
  Two single-series charts, so no legend: the heading says what is plotted.
  Marks follow the data-viz specs: bars and columns at most 24px thick, a 4px rounded data end
  and a square baseline, one blue validated on both surfaces, recessive hairline grid.
  Every chart has a hover tooltip and a table view with the exact values.
*/

export interface Datum {
  key: string;
  label: string;
  value: number;
  /** The exact value, shown in the tooltip and the table. */
  exact?: string;
}

interface ChartProps {
  title: string;
  data: Datum[];
  /** The short value at the end of a bar or on a column cap. */
  format: (value: number) => string;
  /** The heading of the value column in the table view. */
  valueName: string;
  controls?: React.ReactNode;
}

/** Horizontal bars for categories, largest first, each with its value at the tip. */
export function BarList({ title, data, format, valueName, controls }: ChartProps) {
  const [asTable, setAsTable] = useState(false);
  const max = Math.max(...data.map((d) => d.value), 0);

  return (
    <figure className="chart">
      <ChartHead title={title} asTable={asTable} setAsTable={setAsTable} controls={controls} />
      {data.length === 0 ? (
        <p className="secondary small">Sem dados.</p>
      ) : asTable ? (
        <ValueTable title={title} data={data} valueName={valueName} format={format} />
      ) : (
        <ul className="bar-list">
          {data.map((d) => (
            <li key={d.key} className="bar-row" title={`${d.label}: ${d.exact ?? format(d.value)}`}>
              <span className="bar-label">{d.label}</span>
              <span className="bar-track">
                <span className="bar" style={{ width: `${max > 0 ? Math.max((d.value / max) * 70, 0.4) : 0}%` }} />
                <span className="bar-value">{format(d.value)}</span>
              </span>
            </li>
          ))}
        </ul>
      )}
    </figure>
  );
}

const height = 200;
const top = 18;
const bottom = 24;
const left = 56;

/** Columns over time, one per year. The largest column carries its value; the rest show on hover. */
export function ColumnChart({ title, data, format, valueName, controls }: ChartProps) {
  const [asTable, setAsTable] = useState(false);
  const [active, setActive] = useState<number | null>(null);
  // Drawn at the width it is shown at, so text stays 12px instead of scaling with the page.
  const [box, width] = useWidth(640);
  const plotWidth = width - left - 8;
  const plotHeight = height - top - bottom;
  const band = data.length > 0 ? plotWidth / data.length : plotWidth;
  const columnWidth = Math.min(24, band * 0.6);

  const ticks = useMemo(() => niceTicks(Math.max(...data.map((d) => d.value), 0)), [data]);
  const scaleMax = ticks.at(-1) ?? 1;
  const y = (value: number) => top + plotHeight - (scaleMax > 0 ? (value / scaleMax) * plotHeight : 0);
  const largest = data.reduce((best, d, i) => (d.value > (data[best]?.value ?? -Infinity) ? i : best), 0);
  const labelEvery = band < 34 ? 2 : 1;
  const activeDatum = active === null ? undefined : data[active];

  return (
    <figure className="chart">
      <ChartHead title={title} asTable={asTable} setAsTable={setAsTable} controls={controls} />
      {data.length === 0 ? (
        <p className="secondary small">Sem dados.</p>
      ) : asTable ? (
        <ValueTable title={title} data={data} valueName={valueName} format={format} />
      ) : (
        <div className="columns-chart" ref={box} onMouseLeave={() => setActive(null)}>
          <svg viewBox={`0 0 ${width} ${height}`} width={width} height={height} role="img" aria-label={`${title}. Use a vista de tabela para ver os valores.`}>
            <g className="grid">
              {ticks.map((t) => (
                <g key={t}>
                  <line x1={left} x2={width - 8} y1={y(t)} y2={y(t)} />
                  <text className="tick" x={left - 8} y={y(t) + 4} textAnchor="end">{format(t)}</text>
                </g>
              ))}
            </g>
            {data.map((d, i) => {
              const x = left + band * i + (band - columnWidth) / 2;
              const barTop = y(d.value);
              const barHeight = top + plotHeight - barTop;
              return (
                <g key={d.key} className={active === i ? "is-active" : undefined}>
                  <path className="column" d={columnPath(x, barTop, columnWidth, barHeight)} />
                  {i === largest && d.value > 0 && (
                    <text className="cap-label" x={x + columnWidth / 2} y={barTop - 5} textAnchor="middle">{format(d.value)}</text>
                  )}
                  {i % labelEvery === 0 && (
                    <text className="tick" x={x + columnWidth / 2} y={height - 6} textAnchor="middle">{d.label}</text>
                  )}
                  {/* The whole band answers the pointer, above the column, so thin columns are easy to hover. */}
                  <rect className="hit" x={left + band * i} y={top} width={band} height={plotHeight}
                    onMouseEnter={() => setActive(i)} />
                </g>
              );
            })}
          </svg>
          {activeDatum && active !== null && (
            <div className="tooltip" style={{
              left: `${((left + band * active + band / 2) / width) * 100}%`,
              top: `${(y(activeDatum.value) / height) * 100}%`,
            }}>
              <strong>{activeDatum.label}</strong>
              {activeDatum.exact ?? format(activeDatum.value)}
            </div>
          )}
        </div>
      )}
    </figure>
  );
}

function ChartHead({ title, asTable, setAsTable, controls }: {
  title: string; asTable: boolean; setAsTable: (v: boolean) => void; controls?: React.ReactNode;
}) {
  return (
    <figcaption className="chart-head">
      <h3>{title}</h3>
      <span className="chart-controls">
        {controls}
        <button type="button" className="link-button" onClick={() => setAsTable(!asTable)} aria-pressed={asTable}>
          {asTable ? "Ver gráfico" : "Ver tabela"}
        </button>
      </span>
    </figcaption>
  );
}

function ValueTable({ title, data, valueName, format }: { title: string; data: Datum[]; valueName: string; format: (v: number) => string }) {
  const id = useId();
  return (
    <div className="table-scroll">
      <table aria-describedby={id}>
        <caption id={id} className="visually-hidden">{title}</caption>
        <thead>
          <tr><th scope="col"></th><th scope="col" className="num">{valueName}</th></tr>
        </thead>
        <tbody>
          {data.map((d) => (
            <tr key={d.key}><th scope="row">{d.label}</th><td className="num">{d.exact ?? format(d.value)}</td></tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function useWidth(initial: number): [React.RefObject<HTMLDivElement | null>, number] {
  const ref = useRef<HTMLDivElement | null>(null);
  const [width, setWidth] = useState(initial);
  useEffect(() => {
    const element = ref.current;
    if (!element || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(([entry]) => {
      if (entry && entry.contentRect.width > 0) setWidth(Math.round(entry.contentRect.width));
    });
    observer.observe(element);
    return () => observer.disconnect();
  }, []);
  return [ref, width];
}

/** A column with a 4px rounded top and a square base. */
function columnPath(x: number, y: number, w: number, h: number): string {
  if (h <= 0) return "";
  const r = Math.min(4, w / 2, h);
  return `M${x},${y + h}V${y + r}Q${x},${y} ${x + r},${y}H${x + w - r}Q${x + w},${y} ${x + w},${y + r}V${y + h}Z`;
}

/** Three or four round ticks from zero that cover the maximum: 0, 50, 100, 150. */
export function niceTicks(max: number): number[] {
  if (max <= 0) return [0, 1];
  const rough = max / 3;
  const power = 10 ** Math.floor(Math.log10(rough));
  const step = ([1, 2, 2.5, 5, 10].map((m) => m * power).find((s) => s >= rough)) ?? 10 * power;
  const ticks: number[] = [];
  for (let t = 0; t < max + step * 0.999; t += step) ticks.push(Number(t.toPrecision(12)));
  return ticks;
}
