// The /performance page's charts: the times the Release timing workflow (.github/workflows/release-timing.yml) records
// in releases.csv on the repository's perf-data branch, read when the page loads, so that the page shows every release
// recorded since the site was built. Each point is the median of every time recorded for that release, command and way
// of running it, as releases are timed again on later days.

const DATA_URL = "https://raw.githubusercontent.com/nanyx-lang/nanyx/perf-data/releases.csv";

type Row = { version: string; program: string; lines: number; command: string; mode: string; ms: number };

/** The programs, in the order the filter lists them, and what each is. */
const PROGRAMS: Record<string, string> = {
  "thaw-10k": "Thaw grown to 10,000 lines, by copying its rules into more modules",
  thaw: "examples/thaw, a browser game of five modules",
  shop: "examples/shop.nyx, a script",
  four: "A package of four small modules: what checking any package costs, whatever its size",
  "one-line": "A one-line script: what any command costs, whatever the program",
  hello: "nanyx hello: on a new install, its first run, which seeds the shipped packages, and its second; cold is the median of five runs after those",
};

/** The ways of running a command, in the order the charts show them. */
const MODES: Record<string, { title: string; note: string }> = {
  cold: { title: "Cold", note: "A new process, with nothing kept from the last command: the whole program is compiled." },
  kept: { title: "Nothing changed", note: "A new process, after the same command with nothing changed." },
  server: { title: "After an edit, through the compile server", note: "A one-line edit, then the command as a terminal runs it." },
  first: { title: "First run", note: "The first command of a new install, which seeds the shipped packages." },
  second: { title: "Second run", note: "The same command again." },
};

/** The commands, each a series with its colour slot, in fixed order. */
const COMMANDS = ["check", "build", "test", "hello"];

function parse(text: string): Row[] {
  const [header, ...lines] = text.trim().split("\n");
  const names = header.split(",");
  const at = (name: string) => names.indexOf(name);
  return lines
    .map((line) => line.split(","))
    .map((cells) => ({
      version: cells[at("version")],
      program: cells[at("program")],
      lines: Number(cells[at("lines")]) || 0,
      command: cells[at("command")],
      mode: cells[at("mode")],
      ms: Number(cells[at("ms")]),
    }))
    .filter((row) => row.version && Number.isFinite(row.ms));
}

function compareVersions(a: string, b: string) {
  const pa = a.split(".").map(Number);
  const pb = b.split(".").map(Number);
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const d = (pa[i] ?? 0) - (pb[i] ?? 0);
    if (d !== 0) return d;
  }
  return 0;
}

function median(values: number[]) {
  const sorted = [...values].sort((a, b) => a - b);
  const middle = Math.floor(sorted.length / 2);
  return sorted.length % 2 ? sorted[middle] : Math.round((sorted[middle - 1] + sorted[middle]) / 2);
}

type Point = { version: string; ms: number; lines: number; samples: number };
type Series = { command: string; points: Point[] };

/** For one program and mode, each command's medians, release by release. */
function seriesFor(rows: Row[], program: string, mode: string): Series[] {
  return COMMANDS.flatMap((command) => {
    const byVersion = new Map<string, Row[]>();
    for (const row of rows) {
      if (row.program === program && row.mode === mode && row.command === command) {
        byVersion.set(row.version, [...(byVersion.get(row.version) ?? []), row]);
      }
    }
    if (byVersion.size === 0) return [];
    const points = [...byVersion.entries()]
      .sort(([a], [b]) => compareVersions(a, b))
      .map(([version, list]) => ({
        version,
        ms: median(list.map((row) => row.ms)),
        lines: list[list.length - 1].lines,
        samples: list.length,
      }));
    return [{ command, points }];
  });
}

const SVG = "http://www.w3.org/2000/svg";

function element<K extends keyof SVGElementTagNameMap>(name: K, attributes: Record<string, string | number>) {
  const node = document.createElementNS(SVG, name);
  for (const [key, value] of Object.entries(attributes)) node.setAttribute(key, String(value));
  return node;
}

function niceMax(value: number) {
  if (value <= 0) return 1;
  const power = 10 ** Math.floor(Math.log10(value));
  for (const step of [1, 2, 2.5, 5, 10]) {
    if (step * power >= value) return step * power;
  }
  return 10 * power;
}

function formatMs(ms: number) {
  if (ms === 0) return "0";
  return ms >= 1000 ? `${Number((ms / 1000).toFixed(2))} s` : `${Math.round(ms)} ms`;
}

/** One chart: a line per command, the releases along the bottom, milliseconds up the side. */
function drawChart(container: HTMLElement, series: Series[], versions: string[]) {
  const width = 640;
  const height = 240;
  const margin = { top: 12, right: 16, bottom: 28, left: 56 };
  const plotWidth = width - margin.left - margin.right;
  const plotHeight = height - margin.top - margin.bottom;
  const top = niceMax(Math.max(...series.flatMap((s) => s.points.map((p) => p.ms))));
  const x = (version: string) =>
    margin.left + (versions.length === 1 ? plotWidth / 2 : (versions.indexOf(version) / (versions.length - 1)) * plotWidth);
  const y = (ms: number) => margin.top + plotHeight - (ms / top) * plotHeight;

  const svg = element("svg", { viewBox: `0 0 ${width} ${height}`, class: "perf-chart", role: "img" });
  svg.setAttribute("aria-label", series.map((s) => s.command).join(", ") + " times by release");

  for (let i = 0; i <= 4; i++) {
    const ms = (top / 4) * i;
    svg.append(element("line", { x1: margin.left, x2: width - margin.right, y1: y(ms), y2: y(ms), class: "perf-grid" }));
    const label = element("text", { x: margin.left - 8, y: y(ms) + 4, "text-anchor": "end", class: "perf-axis" });
    label.textContent = formatMs(Math.round(ms));
    svg.append(label);
  }

  const every = Math.max(1, Math.ceil(versions.length / 8));
  versions.forEach((version, i) => {
    if (i % every !== 0 && i !== versions.length - 1) return;
    const label = element("text", { x: x(version), y: height - 8, "text-anchor": "middle", class: "perf-axis" });
    label.textContent = version;
    svg.append(label);
  });

  const crosshair = element("line", { y1: margin.top, y2: margin.top + plotHeight, class: "perf-crosshair" });
  crosshair.style.display = "none";
  svg.append(crosshair);

  for (const s of series) {
    const slot = COMMANDS.indexOf(s.command) % 3;
    const path = s.points.map((p, i) => `${i ? "L" : "M"}${x(p.version)},${y(p.ms)}`).join(" ");
    svg.append(element("path", { d: path, class: `perf-line perf-series-${slot}` }));
    for (const p of s.points) {
      svg.append(element("circle", { cx: x(p.version), cy: y(p.ms), r: 4, class: `perf-dot perf-series-${slot}` }));
    }
  }

  const tooltip = document.createElement("div");
  tooltip.className = "perf-tooltip";
  tooltip.hidden = true;

  const hit = element("rect", { x: margin.left - 8, y: 0, width: plotWidth + 16, height, fill: "transparent" });
  hit.addEventListener("pointermove", (event) => {
    const box = svg.getBoundingClientRect();
    const px = ((event.clientX - box.left) / box.width) * width;
    const version = versions.reduce((best, v) => (Math.abs(x(v) - px) < Math.abs(x(best) - px) ? v : best));
    crosshair.setAttribute("x1", String(x(version)));
    crosshair.setAttribute("x2", String(x(version)));
    crosshair.style.display = "";
    const lines = series
      .map((s) => ({ s, p: s.points.find((p) => p.version === version) }))
      .filter((e) => e.p)
      .map(
        ({ s, p }) =>
          `<div><span class="perf-swatch perf-series-${COMMANDS.indexOf(s.command) % 3}"></span>${s.command} <b>${formatMs(p!.ms)}</b>` +
          `${p!.samples > 1 ? ` <span class="perf-muted">(median of ${p!.samples} days)</span>` : ""}</div>`,
      );
    const lineCount = series.flatMap((s) => s.points).find((p) => p.version === version)?.lines;
    tooltip.innerHTML =
      `<div class="perf-tooltip-title">${version}${lineCount ? ` <span class="perf-muted">· ${lineCount.toLocaleString()} lines</span>` : ""}</div>` +
      (lines.join("") || `<div class="perf-muted">Not timed</div>`);
    tooltip.hidden = false;
    const left = (x(version) / width) * box.width;
    tooltip.style.left = `${Math.min(left + 12, box.width - 220)}px`;
    tooltip.style.top = `${((event.clientY - box.top) / box.height) * box.height}px`;
  });
  hit.addEventListener("pointerleave", () => {
    crosshair.style.display = "none";
    tooltip.hidden = true;
  });
  svg.append(hit);

  const frame = document.createElement("div");
  frame.className = "perf-frame";
  frame.append(svg, tooltip);
  container.append(frame);
}

function legend(commands: string[]) {
  const node = document.createElement("div");
  node.className = "perf-legend";
  node.innerHTML = commands
    .map((c) => `<span><span class="perf-swatch perf-series-${COMMANDS.indexOf(c) % 3}"></span>${c}</span>`)
    .join("");
  return node;
}

function table(rows: Row[], program: string) {
  const picked = rows.filter((row) => row.program === program);
  const keys = new Map<string, Row[]>();
  for (const row of picked) {
    const key = `${row.version}|${row.command}|${row.mode}`;
    keys.set(key, [...(keys.get(key) ?? []), row]);
  }
  const body = [...keys.entries()]
    .sort(([a], [b]) => compareVersions(b.split("|")[0], a.split("|")[0]) || a.localeCompare(b))
    .map(([key, list]) => {
      const [version, command, mode] = key.split("|");
      return `<tr><td>${version}</td><td>${list[list.length - 1].lines || ""}</td><td>${command}</td><td>${MODES[mode]?.title ?? mode}</td><td class="perf-number">${median(list.map((r) => r.ms))}</td><td class="perf-number">${list.length}</td></tr>`;
    })
    .join("");
  const details = document.createElement("details");
  details.className = "perf-table";
  details.innerHTML =
    `<summary>The times as a table</summary><table><thead><tr><th>Release</th><th>Lines</th><th>Command</th><th>How</th>` +
    `<th class="perf-number">Milliseconds</th><th class="perf-number">Days timed</th></tr></thead><tbody>${body}</tbody></table>`;
  return details;
}

function render(root: HTMLElement, rows: Row[], program: string) {
  const charts = root.querySelector<HTMLElement>("[data-perf-charts]")!;
  charts.replaceChildren();
  const description = document.createElement("p");
  description.className = "perf-muted";
  description.textContent = PROGRAMS[program] ?? "";
  charts.append(description);

  const versions = [...new Set(rows.map((row) => row.version))].sort(compareVersions);
  for (const [mode, { title, note }] of Object.entries(MODES)) {
    const series = seriesFor(rows, program, mode);
    if (series.length === 0) continue;
    const shown = versions.filter((v) => series.some((s) => s.points.some((p) => p.version === v)));
    const section = document.createElement("section");
    section.className = "perf-section";
    section.innerHTML = `<h2>${title}</h2><p class="perf-muted">${note}</p>`;
    if (series.length > 1) section.append(legend(series.map((s) => s.command)));
    drawChart(section, series, shown);
    charts.append(section);
  }
  charts.append(table(rows, program));
}

async function start() {
  const root = document.querySelector<HTMLElement>("[data-perf]");
  if (!root || root.dataset.wired) return;
  root.dataset.wired = "true";
  const status = root.querySelector<HTMLElement>("[data-perf-status]")!;
  let rows: Row[];
  try {
    const response = await fetch(DATA_URL, { cache: "no-cache" });
    if (!response.ok) throw new Error(`${response.status} ${response.statusText}`);
    rows = parse(await response.text());
  } catch (error) {
    status.textContent = `The times couldn't be read from ${DATA_URL}: ${error}`;
    return;
  }
  if (rows.length === 0) {
    status.textContent = "No release has been timed yet.";
    return;
  }
  status.hidden = true;

  const filter = root.querySelector<HTMLElement>("[data-perf-filter]")!;
  const programs = Object.keys(PROGRAMS).filter((p) => rows.some((row) => row.program === p));
  let picked = programs[0];
  const buttons = programs.map((program) => {
    const button = document.createElement("button");
    button.type = "button";
    button.textContent = program;
    button.className = "perf-filter-button";
    button.addEventListener("click", () => {
      picked = program;
      for (const b of buttons) b.setAttribute("aria-pressed", String(b === button));
      render(root, rows, picked);
    });
    button.setAttribute("aria-pressed", String(program === picked));
    return button;
  });
  filter.replaceChildren(...buttons);
  render(root, rows, picked);
}

document.addEventListener("astro:page-load", start);
