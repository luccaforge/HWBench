import { h } from './util.js';

const HARDWARE = [['', 'Todas as peças'], ['gpu', 'GPU'], ['cpu', 'CPU'], ['memory', 'Memória e sistema'], ['drive', 'Discos'], ['board', 'Placa-mãe'], ['network', 'Rede'], ['other', 'Outros']];
const TYPES = [['', 'Todos os tipos'], ['temp', 'Temperatura'], ['usage', 'Uso'], ['power', 'Consumo'], ['fan', 'Ventoinhas'], ['clock', 'Clock'], ['volt', 'Tensão'], ['current', 'Corrente'], ['other', 'Outros']];
const ORDER = ['gpu', 'cpu', 'memory', 'board', 'drive', 'network', 'other'];
const plain = s => s.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

/** Tabela de sensores agrupada por dispositivo, com busca e filtros. */
export class SensorTable {
  /** columns: [{ title, hint?, strong? }]; onPick(key) alterna o sensor no gráfico. */
  constructor(root, columns, onPick, type = '') {
    Object.assign(this, { root, columns, onPick, rows: new Map(), closed: new Set() });
    const pick = (list, label, value = '') => h('select', { 'aria-label': label, onchange: () => this.filter() },
      list.map(([v, t]) => h('option', { value: v, selected: v === value }, t)));
    this.search = h('input', { type: 'search', placeholder: 'Buscar sensor', 'aria-label': 'Buscar sensor', oninput: () => this.filter() });
    this.hw = pick(HARDWARE, 'Peça');
    this.type = pick(TYPES, 'Tipo de sensor', type);
    this.none = h('div', { class: 'none', hidden: true }, 'Nenhum sensor corresponde ao filtro.');
    this.table = h('table', { class: 'grid' });
    root.replaceChildren(h('div', { class: 'filters' }, this.search, this.hw, this.type), this.scroll = h('div', { class: 'scroll' }, this.table, this.none));
  }

  setSensors(sensors) {
    this.rows.clear();
    this.groups = [];
    const byDevice = [...Map.groupBy(sensors, s => s.device)]
      .sort((a, b) => ORDER.indexOf(a[1][0].hardware) - ORDER.indexOf(b[1][0].hardware));
    const bodies = byDevice.map(([device, list]) => {
      const toggle = h('button', { type: 'button', 'aria-expanded': String(!this.closed.has(device)), onclick: () => {
        this.closed.has(device) ? this.closed.delete(device) : this.closed.add(device);
        this.filter();
      } }, h('span', { title: device }, device));
      const group = { device, toggle, rows: [], body: h('tbody', {}, h('tr', { class: 'group' }, h('td', { colSpan: this.columns.length + 1 }, toggle))) };
      for (const info of list) {
        const swatch = h('i'), cells = this.columns.map(c => h('td', { class: c.strong ? 'strong' : '' }));
        const button = h('button', { type: 'button', class: 'pick', 'aria-pressed': 'false', title: info.label }, swatch, h('span', {}, info.label));
        const tr = h('tr', { class: 'sensor', onclick: () => this.onPick(info.key) }, h('td', {}, button), cells);
        const row = { info, tr, cells, swatch, button, text: plain(info.device + ' ' + info.label) };
        this.rows.set(info.key, row);
        group.rows.push(row);
        group.body.append(tr);
      }
      this.groups.push(group);
      return group.body;
    });
    this.table.replaceChildren(h('thead', {}, h('tr', {}, h('th', {}, 'Sensor'), this.columns.map(c => h('th', { title: c.hint }, c.title)))), ...bodies);
    this.filter();
  }

  filter() {
    const words = plain(this.search.value).split(/\s+/).filter(Boolean);
    let any = false;
    for (const g of this.groups ?? []) {
      let visible = 0;
      const open = !this.closed.has(g.device) || words.length > 0;
      for (const r of g.rows) {
        const ok = (!this.hw.value || r.info.hardware === this.hw.value)
          && (!this.type.value || r.info.type === this.type.value || (this.type.value === 'other' && r.info.type === 'none'))
          && words.every(w => r.text.includes(w));
        r.tr.hidden = !ok || !open;
        if (ok) visible++;
      }
      g.toggle.setAttribute('aria-expanded', String(open));
      g.body.hidden = !visible;
      any ||= visible > 0;
    }
    this.none.hidden = any;
  }

  /** Busca, filtros, grupos fechados e rolagem, para refazer a tabela igual. */
  get state() {
    return { search: this.search.value, hw: this.hw.value, type: this.type.value, closed: [...this.closed], scroll: this.scroll.scrollTop };
  }
  restore(s) {
    if (!s) return;
    this.search.value = s.search;
    this.hw.value = s.hw;
    this.type.value = s.type;
    this.closed = new Set(s.closed);
    this.filter();
    this.scroll.scrollTop = s.scroll;
  }

  /** cells: textos na ordem das colunas; um item pode ser { text, class }. */
  setRow(key, cells) {
    const row = this.rows.get(key);
    if (!row) return;
    cells.forEach((c, i) => {
      const text = c?.text ?? c ?? '–', td = row.cells[i];
      if (td.textContent !== text) td.textContent = text;
      if (c?.class) td.className = c.class + (this.columns[i].strong ? ' strong' : '');
    });
  }

  /** colors: Map de chave para cor dos sensores que estão no gráfico. */
  mark(colors) {
    for (const [key, r] of this.rows) {
      const color = colors.get(key);
      r.tr.classList.toggle('on', !!color);
      r.button.setAttribute('aria-pressed', String(!!color));
      r.swatch.style.background = color ?? '';
      r.swatch.style.boxShadow = color ? 'none' : '';
    }
  }
}
