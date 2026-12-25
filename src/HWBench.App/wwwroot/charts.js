import { h, $, num, val, full, clock, shortDevice, unitOf } from './util.js';

// Paleta categórica para fundo escuro, em ordem fixa. A cor acompanha o sensor, não a posição.
export const COLORS = ['#338ced', '#e76624', '#00a888', '#d28e05', '#e24d8b', '#0aac23', '#9887ef', '#eb6263'];
export const BEFORE = COLORS[1], AFTER = COLORS[0];
const INK = '#f4f4f6', MUTED = '#a2a2ae', GRID = '#24242b', SURFACE = '#121216', FONT = 'Bahnschrift, "Segoe UI", sans-serif';
const QUANTITY = { temp: 'Temperatura', volt: 'Tensão', fan: 'Ventoinhas', current: 'Corrente', power: 'Consumo', clock: 'Clock', usage: 'Uso', other: 'Outros', none: 'Outros' };

/** Sensores com o mesmo grupo dividem o mesmo gráfico. */
export const chartGroup = info => info.type + '|' + info.unit;

/** Conjunto de gráficos: um painel por unidade, para nunca misturar escalas no mesmo eixo. */
export class Board {
  constructor(root, { onRemove, zoom = true } = {}) {
    Object.assign(this, { root, onRemove, zoom, panels: [], signature: null });
    this.sync = uPlot.sync('b' + Math.random());
  }

  /** series: [{ id, info, color, label?, values, stats }] sobre o mesmo eixo x, em segundos. */
  set(x, series) {
    const signature = series.map(s => s.id + s.color + s.info.label).join('|');
    if (signature !== this.signature) this.build(x, series, signature);
    else for (const p of this.panels) p.update(x, series.filter(s => p.ids.has(s.id)));
  }

  /** Sensores destacados, um por painel no máximo. */
  get focused() { return this.panels.map(p => p.focus).filter(Boolean); }
  focus(ids) { for (const p of this.panels) for (const id of ids ?? []) if (p.ids.has(id) && p.focus !== id) p.toggleFocus(id); }
  /** Verdadeiro se o usuário aproximou um trecho do gráfico. */
  get zoomed() {
    return this.zoom && this.panels.some(({ u }) => {
      const x = u.data[0], { min, max } = u.scales.x;
      return x.length > 1 && (Math.abs(min - x[0]) > 1e-6 || Math.abs(max - x.at(-1)) > 1e-6);
    });
  }

  build(x, series, signature) {
    this.destroy();
    this.signature = signature;
    this.root.classList.toggle('empty', !series.length);
    if (!series.length) { this.root.replaceChildren('Escolha um sensor na lista para ver o gráfico.'); return; }
    const groups = Map.groupBy(series, s => chartGroup(s.info));
    this.root.replaceChildren();
    for (const list of groups.values()) this.panels.push(new Panel(this, x, list));
  }

  destroy() {
    for (const p of this.panels) p.destroy();
    this.panels = [];
    this.signature = null;
    this.root.replaceChildren();
  }
}

class Panel {
  constructor(board, x, series) {
    Object.assign(this, { board, series, focus: null, ids: new Set(series.map(s => s.id)) });
    const { info } = series[0];
    this.info = info;
    this.rows = new Map();
    const body = h('tbody');
    for (const s of series) {
      const row = { min: h('td'), avg: h('td'), max: h('td') };
      const name = [h('i', { class: 'key', style: { background: s.color } }), h('span', { title: `${s.info.device}\n${s.info.label}` }, s.label ?? fullName(s.info))];
      row.who = series.length > 1
        ? h('button', { class: 'who', type: 'button', 'aria-pressed': 'false', title: 'Destacar no gráfico', onclick: () => this.toggleFocus(s.id) }, name)
        : h('div', { class: 'who' }, name);
      body.append(h('tr', {}, h('td', {}, row.who), row.min, row.avg, row.max, h('td', {},
        board.onRemove && h('button', { class: 'remove', type: 'button', title: 'Tirar do gráfico', 'aria-label': 'Tirar ' + s.info.label + ' do gráfico', onclick: () => board.onRemove(s.id) }, '×'))));
      this.rows.set(s.id, row);
    }
    const unit = unitOf(info);
    this.plot = h('div', { class: 'plot' });
    this.el = h('div', { class: 'panel' },
      h('h3', {}, QUANTITY[info.type], unit && h('span', {}, ` em ${unit}`)),
      h('table', { class: 'legend' }, h('thead', {}, h('tr', {}, h('th'), h('th', {}, 'Mín.'), h('th', {}, 'Média'), h('th', {}, 'Máx.'), h('th'))), body),
      this.plot);
    board.root.append(this.el);
    this.u = new uPlot(this.options(), this.data(x), this.plot);
    this.legend();
    this.resize = new ResizeObserver(() => {
      const width = this.plot.clientWidth;
      if (width > 0 && width !== this.u.width) this.u.setSize({ width, height: 232 });
    });
    this.resize.observe(this.plot);
  }

  data(x) { return [x, ...this.series.map(s => s.values)]; }

  update(x, series) {
    this.series = series;
    this.u.setData(this.data(x));
    this.legend();
  }

  legend() {
    for (const s of this.series) {
      const r = this.rows.get(s.id);
      r.min.textContent = val(s.info, s.stats?.min);
      r.avg.textContent = val(s.info, s.stats?.avg, true);
      r.max.textContent = val(s.info, s.stats?.max);
    }
  }

  toggleFocus(id) {
    this.focus = this.focus === id ? null : id;
    this.series.forEach((s, i) => {
      this.rows.get(s.id).who.setAttribute('aria-pressed', String(this.focus === s.id));
      this.u.series[i + 1].alpha = this.focus && this.focus !== s.id ? .22 : 1;
    });
    this.u.redraw(false);
  }

  options() {
    const { info } = this, axisDigits = info.type === 'volt' ? 2 : 0;
    const axis = { stroke: MUTED, font: `13px ${FONT}`, grid: { stroke: GRID, width: 1 }, ticks: { show: false } };
    return {
      width: this.plot.clientWidth || 600, height: 232,
      legend: { show: false },
      padding: [14, 12, 0, 0],
      scales: { x: { time: false }, y: { range: (_, lo, hi) => yRange(info, lo, hi) } },
      axes: [
        { ...axis, size: 32, space: 74, incrs: [1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 900, 1800, 3600, 7200, 14400, 36000], values: (_, v) => v.map(s => clock(s)) },
        { ...axis, size: 58, space: 36, values: (_, v, __, ___, step) => v.map(n => num(n, step >= 1 ? 0 : Math.max(axisDigits, Math.min(3, Math.ceil(-Math.log10(step)))))) },
      ],
      // Com uma única amostra não há linha para desenhar: mostra o ponto.
      series: [{}, ...this.series.map(s => ({ stroke: s.color, width: 2, points: { show: u => u.data[0].length < 2, size: 8, fill: s.color }, cap: 'round' }))],
      cursor: {
        sync: { key: this.board.sync.key }, y: false,
        drag: { x: this.board.zoom, y: false },
        points: { size: 9, width: 2, stroke: SURFACE, fill: (u, i) => this.series[i - 1].color },
      },
      hooks: {
        ready: [u => {
          u.over.addEventListener('mouseenter', () => { this.hover = true; });
          u.over.addEventListener('mouseleave', () => { this.hover = false; $('#tip').hidden = true; });
        }],
        setCursor: [u => this.hover && this.tooltip(u)],
        draw: [u => this.marks(u)],
      },
    };
  }

  tooltip(u) {
    const tip = $('#tip'), { idx, left } = u.cursor;
    if (idx == null || left < 0) { tip.hidden = true; return; }
    const rows = this.series.map(s => h('div', {}, h('i', { class: 'key', style: { background: s.color } }),
      h('b', {}, full(s.info, near(s.values, idx))), h('span', {}, s.label ?? s.info.label)));
    tip.replaceChildren(h('time', {}, clock(u.data[0][idx])), ...rows);
    tip.hidden = false;
    const box = u.over.getBoundingClientRect(), size = tip.getBoundingClientRect();
    let x = box.left + left + 16;
    if (x + size.width > innerWidth - 8) x = box.left + left - size.width - 16;
    tip.style.left = Math.max(8, x) + 'px';
    tip.style.top = Math.max(8, Math.min(box.top + 8, innerHeight - size.height - 8)) + 'px';
  }

  /** Média tracejada e pontos de mínimo e máximo do sensor em destaque. */
  marks(u) {
    const s = this.series.length === 1 ? this.series[0] : this.series.find(x => x.id === this.focus);
    if (!s?.stats || s.stats.min === s.stats.max) return;
    const { ctx } = u, r = devicePixelRatio, { left, top, width, height } = u.bbox;
    ctx.save();
    ctx.font = `${13 * r}px ${FONT}`;
    const text = (t, x, y, align) => {
      ctx.textAlign = align;
      ctx.lineWidth = 4 * r; ctx.lineJoin = 'round'; ctx.strokeStyle = SURFACE;
      ctx.strokeText(t, x, y); ctx.fillStyle = INK; ctx.fillText(t, x, y);
    };
    const y = u.valToPos(s.stats.avg, 'y', true);
    if (y > top && y < top + height) {
      ctx.strokeStyle = MUTED; ctx.lineWidth = 1.5 * r; ctx.setLineDash([6 * r, 4 * r]);
      ctx.beginPath(); ctx.moveTo(left, y); ctx.lineTo(left + width, y); ctx.stroke(); ctx.setLineDash([]);
      ctx.textBaseline = 'bottom';
      text('Média ' + val(s.info, s.stats.avg, true), left + width - 4 * r, y - 4 * r, 'right');
    }
    for (const [name, target, below] of [['Mín.', s.stats.min, true], ['Máx.', s.stats.max, false]]) {
      const i = s.values.findIndex(v => v != null && Math.abs(v - target) < 1e-3);
      if (i < 0) continue;
      const px = u.valToPos(u.data[0][i], 'x', true), py = u.valToPos(target, 'y', true);
      if (px < left - 1 || px > left + width + 1) continue;
      ctx.beginPath(); ctx.arc(px, py, 6 * r, 0, 7); ctx.fillStyle = SURFACE; ctx.fill();
      ctx.beginPath(); ctx.arc(px, py, 4 * r, 0, 7); ctx.fillStyle = s.color; ctx.fill();
      ctx.textBaseline = below ? 'top' : 'bottom';
      const side = px < left + 60 * r ? 'left' : px > left + width - 60 * r ? 'right' : 'center';
      text(`${name} ${val(s.info, target)}`, px, py + (below ? 8 : -8) * r, side);
    }
    ctx.restore();
  }

  destroy() { this.resize.disconnect(); this.u.destroy(); if (this.hover) $('#tip').hidden = true; }
}

function fullName({ device, label }) {
  const d = shortDevice(device);
  return label.toLowerCase().startsWith(d.toLowerCase()) ? label : `${d}: ${label}`;
}

/** Ao sobrepor dois registros os instantes não coincidem; usa a amostra vizinha. */
function near(values, i) {
  for (let d = 0; d <= 4; d++) {
    if (values[i - d] != null) return values[i - d];
    if (values[i + d] != null) return values[i + d];
    if (values[i] === null) return null; // lacuna de verdade
  }
  return null;
}

function yRange(info, lo, hi) {
  if (lo == null) return [0, 100];
  if (info.unit === '%' && lo >= 0 && hi <= 100) return [0, 100];
  const minSpan = { temp: 10, volt: .05, fan: 200, power: 20, clock: 200 }[info.type] ?? 1;
  const span = Math.max(hi - lo, minSpan), mid = (lo + hi) / 2, pad = span * .16;
  const bottom = mid - span / 2 - pad;
  return [lo >= 0 ? Math.max(0, bottom) : bottom, mid + span / 2 + pad];
}
