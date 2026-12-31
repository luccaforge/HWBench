import { h, $, on, call, busy, num, val, full, signed, clock, duration, when, deviceName, unitOf, parseAmbient, ambientText, workloadText, toast, guard, confirmDialog } from './util.js';
import { Board, chartGroup, COLORS, BEFORE, AFTER } from './charts.js';
import { SensorTable } from './table.js';

const SLOT_NAMES = {
  gpuTemp: 'Temperatura da GPU', gpuHotspot: 'Hotspot da GPU', gpuMemTemp: 'Memória da GPU', gpuUsage: 'Uso da GPU', gpuPower: 'Consumo da GPU', gpuFan: 'Ventoinha da GPU', gpuClock: 'Clock da GPU',
  cpuTemp: 'Temperatura da CPU', cpuUsage: 'Uso da CPU', cpuPower: 'Consumo da CPU', cpuFan: 'Ventoinha da CPU', cpuClock: 'Clock da CPU',
};
const TEMP_SLOTS = ['gpuTemp', 'gpuHotspot', 'gpuMemTemp', 'cpuTemp'];
const DEFAULT_CHART = ['gpuTemp', 'gpuHotspot', 'cpuTemp', 'gpuPower', 'cpuPower'];

// ---------- Seleção de sensores para o gráfico ----------
/** Guarda quais sensores estão no gráfico. Cada um mantém a sua cor até sair. */
class Selection {
  constructor(name) {
    this.name = name;
    try { this.colors = new Map(JSON.parse(localStorage.getItem(name)) ?? []); }
    catch { this.colors = new Map(); }
  }
  /** Primeira cor livre entre os sensores que dividem o mesmo gráfico. */
  freeColor(key, infoOf) {
    const group = chartGroup(infoOf(key));
    const used = [...this.colors].filter(([k]) => infoOf(k) && chartGroup(infoOf(k)) === group).map(([, c]) => c);
    return COLORS.find(c => !used.includes(c));
  }
  /** infoOf(chave) devolve os dados do sensor, ou nada se ele não existir aqui. */
  toggle(key, infoOf) {
    if (this.colors.has(key)) this.colors.delete(key);
    else {
      for (const k of this.colors.keys()) if (!infoOf(k)) this.colors.delete(k);
      const free = this.freeColor(key, infoOf);
      if (!free) { toast(`Cada gráfico aceita até ${COLORS.length} sensores. Tire um deste tipo para adicionar outro.`, true); return false; }
      this.colors.set(key, free);
    }
    localStorage.setItem(this.name, JSON.stringify([...this.colors]));
    return true;
  }
  /** Se nada do que foi escolhido existe aqui, começa pelos sensores principais. */
  ensure(infoOf, defaults) {
    if ([...this.colors.keys()].some(k => infoOf(k))) return;
    this.colors = new Map();
    for (const k of defaults) this.colors.set(k, this.freeColor(k, infoOf));
  }
}

// ---------- Navegação ----------
let view = 'monitor';
function show(name) {
  view = name;
  for (const s of document.querySelectorAll('main > section')) s.hidden = s.id !== name;
  const tab = name === 'record' ? 'records' : name;
  for (const b of $('#nav').children) b.dataset.view === tab ? b.setAttribute('aria-current', 'page') : b.removeAttribute('aria-current');
  $('main').scrollTop = 0;
  $('#tip').hidden = true;
  if (name === 'monitor') drawLive();
}
$('#nav').addEventListener('click', guard(async e => {
  const target = e.target.closest('button')?.dataset.view;
  if (target === 'records') await openRecords();
  else if (target === 'compare') await openCompare();
  else if (target === 'settings') await openSettings();
  else if (target) show(target);
}));

// ================= Monitorar =================
const WINDOW_SECONDS = 3600;
const live = { state: null, catalog: null, times: [], buffers: new Map(), last: null, recording: null, recStart: null };
const liveSelection = new Selection('grafico-ao-vivo');
const liveBoard = new Board($('#live-charts'), { onRemove: key => pickLive(key), zoom: false });
const liveTable = new SensorTable($('#live-table'), [{ title: 'Atual', strong: true }, { title: 'Mín.' }, { title: 'Média' }, { title: 'Máx.' }], key => pickLive(key));

function pickLive(key) {
  if (!liveSelection.toggle(key, k => live.info.get(k))) return;
  liveTable.mark(liveSelection.colors);
  drawLive();
}

const STATUS = {
  connected: ['ok', 'HWiNFO conectado'], hwinfoNotRunning: ['off', 'HWiNFO fechado'], sharedMemoryOff: ['off', 'Leitura desligada'], restartNeeded: ['off', 'Reinicie o HWiNFO'],
  accessDenied: ['off', 'Sem permissão'], stale: ['off', 'Sensores parados'],
};
function setState(state) {
  if (!state) return;
  if (live.state === 'connected' && state !== 'connected' && live.times.length) {
    live.times.push(Date.now() / 1000);
    for (const b of live.buffers.values()) b.push(null);
  }
  live.state = state;
  const [cls, text] = STATUS[state];
  $('#status').className = 'status ' + cls;
  $('#status span').textContent = $('#status').title = document.body.dataset.demo ? 'Demonstração' : text;
  renderConnection();
  renderRecorder();
}

function renderConnection() {
  const ready = !!live.catalog, ok = live.state === 'connected';
  $('#live').hidden = !ready;
  $('#help').hidden = ready || ok || !live.state;
  $('#banner').hidden = ok || !ready;
  if (ok) return;
  const steps = {
    hwinfoNotRunning: ['O HWiNFO está fechado', 'O HWBench mostra os sensores que o HWiNFO lê. Abra o HWiNFO para começar.', [
      ['Abra o ', h('b', {}, 'HWiNFO64'), ' e entre na janela de sensores.'],
      ['Nas configurações dele, em ', h('b', {}, 'General / User Interface'), ', deixe marcada a opção ', h('b', {}, 'Shared Memory Support'), '.']]],
    sharedMemoryOff: ['Falta liberar a leitura no HWiNFO', 'O HWiNFO está aberto, mas a opção que compartilha os sensores está desligada. Na versão gratuita ela se desliga sozinha a cada 12 horas.', [
      ['Perto do relógio do Windows, clique com o botão direito no ícone do ', h('b', {}, 'HWiNFO'), ' e abra ', h('b', {}, 'Settings'), '.'],
      ['Na aba ', h('b', {}, 'General / User Interface'), ', marque ', h('b', {}, 'Shared Memory Support'), '.'],
      ['Clique em ', h('b', {}, 'OK'), '.'],
      ['Se nada mudar aqui, ', h('b', {}, 'feche o HWiNFO por completo e abra de novo'), '.']]],
    restartNeeded: ['Falta só reiniciar o HWiNFO', 'A opção Shared Memory Support já está marcada, mas o HWiNFO ainda não começou a compartilhar os sensores. Reiniciar o HWBench não resolve: é o HWiNFO que precisa ser reiniciado.', [
      ['Perto do relógio do Windows, clique com o botão direito no ícone do ', h('b', {}, 'HWiNFO'), ' e escolha a opção de sair. Fechar a janela no X pode só minimizar.'],
      ['Abra o ', h('b', {}, 'HWiNFO64'), ' de novo.'],
      ['Se esta tela continuar, desmarque e marque ', h('b', {}, 'Shared Memory Support'), ' nas configurações dele e repita.']]],
    accessDenied: ['O Windows bloqueou a leitura dos sensores', 'O HWiNFO está compartilhando os sensores, mas este programa não teve permissão para ler.', [
      ['Feche o HWBench.'], ['Clique com o botão direito nele e escolha ', h('b', {}, 'Executar como administrador'), '.']]],
    stale: ['Os sensores pararam de atualizar', 'O HWiNFO está aberto, mas não envia leituras novas há mais de 15 segundos.', [
      ['Abra a janela de sensores do ', h('b', {}, 'HWiNFO'), ' e confira se os valores estão mudando.'], ['Se estiverem parados, feche e abra o HWiNFO de novo.']]],
  }[live.state];
  if (!steps) return;
  const [title, text, list] = steps;
  $('#help').replaceChildren(h('h1', {}, title), h('p', {}, text), h('ol', {}, list.map(l => h('li', {}, l))), checkRow());
  const short = { hwinfoNotRunning: 'O HWiNFO foi fechado. Abra de novo para voltar a ler os sensores.', sharedMemoryOff: 'O HWiNFO parou de compartilhar os sensores. Em Settings, General / User Interface, marque Shared Memory Support de novo.', restartNeeded: 'O HWiNFO não está compartilhando os sensores, mesmo com a opção marcada. Feche o HWiNFO por completo e abra de novo.', accessDenied: text, stale: text }[live.state];
  $('#banner').textContent = short + (live.recording ? ' A gravação continua e o que já foi lido está guardado.' : '');
}

/** A verificação já é automática; o botão existe para dar uma resposta na hora. */
function checkRow() {
  const note = h('p', { class: 'wait', role: 'status' }, 'Verificando sozinho o tempo todo. Os sensores aparecem aqui assim que a leitura começar.');
  const button = h('button', { class: 'btn primary', onclick: guard(async () => {
    button.disabled = true;
    note.textContent = 'Verificando…';
    await new Promise(r => setTimeout(r, 900)); // tempo para pelo menos uma leitura nova
    const { state } = await call('init');
    button.disabled = false;
    const time = new Date().toLocaleTimeString('pt-BR');
    note.textContent = state === 'connected' ? 'Conectado!' : `Verificado às ${time}: ` + ({
      hwinfoNotRunning: 'o HWiNFO está fechado.', sharedMemoryOff: 'a opção ainda está desligada no HWiNFO.',
      restartNeeded: 'a opção está marcada, mas o HWiNFO ainda precisa ser reiniciado.' }[state] ?? 'ainda sem leitura dos sensores.');
  }) }, 'Já fiz, verificar agora');
  return h('div', { class: 'check' }, button, note);
}

function setCatalog(catalog) {
  if (!catalog) return;
  live.catalog = catalog;
  const old = live.buffers;
  live.buffers = new Map(catalog.sensors.map(s => [s.key, old.get(s.key) ?? new Array(live.times.length).fill(null)]));
  live.info = new Map(catalog.sensors.map(s => [s.key, s]));
  const main = DEFAULT_CHART.filter(s => s in catalog.metrics).map(s => catalog.sensors[catalog.metrics[s]].key);
  liveSelection.ensure(k => live.info.get(k), main.length ? main : catalog.sensors.slice(0, 1).map(s => s.key));
  liveTable.setSensors(catalog.sensors);
  liveTable.mark(liveSelection.colors);
  buildHardware();
  renderConnection();
}

let early = []; // leituras que chegam antes de o histórico ser devolvido
function onTick(t) {
  if (early) { early.push(t); return; }
  if (!live.catalog || t.values.length !== live.catalog.sensors.length) return;
  live.last = t;
  live.times.push(t.time / 1000);
  live.catalog.sensors.forEach((s, i) => live.buffers.get(s.key).push(t.values[i]));
  const drop = live.times.findIndex(x => x >= t.time / 1000 - WINDOW_SECONDS);
  if (drop > 120) { // descarta em blocos, para não deslocar as listas a cada leitura
    live.times.splice(0, drop);
    for (const b of live.buffers.values()) b.splice(0, drop);
  }
  if (view === 'monitor' && !document.hidden) drawLive();
}
document.addEventListener('visibilitychange', () => { if (!document.hidden && view === 'monitor') drawLive(); });

function drawLive() {
  const { last, catalog } = live;
  if (!last || !catalog) return;
  catalog.sensors.forEach((s, i) => {
    const st = last.stats[i];
    liveTable.setRow(s.key, [full(s, last.values[i]), val(s, st?.min), val(s, st?.avg, true), val(s, st?.max)]);
  });
  updateHardware();

  const start = live.recStart ?? live.times[0];
  const from = Math.max(0, live.times.findIndex(t => t >= start - .001));
  const x = live.times.slice(from).map(t => t - start);
  const index = new Map(catalog.sensors.map((s, i) => [s.key, i]));
  liveBoard.set(x, [...liveSelection.colors].filter(([k]) => index.has(k)).map(([key, color]) => ({
    id: key, info: live.info.get(key), color, values: live.buffers.get(key).slice(from), stats: last.stats[index.get(key)],
  })));
}

// ----- Painéis de GPU e CPU -----
let hardwareParts = [];
function buildHardware() {
  const { sensors, metrics } = live.catalog;
  hardwareParts = [];
  const root = $('#hardware');
  root.replaceChildren();
  for (const [part, main, rest] of [
    ['GPU', 'gpuTemp', [['gpuHotspot', 'Hotspot'], ['gpuMemTemp', 'Memória'], ['gpuUsage', 'Uso'], ['gpuPower', 'Consumo'], ['gpuFan', 'Ventoinha'], ['gpuClock', 'Clock']]],
    ['CPU', 'cpuTemp', [['cpuUsage', 'Uso'], ['cpuPower', 'Consumo'], ['cpuFan', 'Ventoinha'], ['cpuClock', 'Clock']]],
  ]) {
    if (!(main in metrics)) continue;
    const i = metrics[main], info = sensors[i];
    const value = h('span'), range = h('div', { class: 'range' });
    hardwareParts.push(t => {
      value.textContent = val(info, t.values[i]);
      const s = t.stats[i];
      range.replaceChildren('mín. ', h('b', {}, val(info, s?.min)), '  média ', h('b', {}, val(info, s?.avg)), '  máx. ', h('b', {}, val(info, s?.max)));
    });
    const facts = rest.filter(([slot]) => slot in metrics).map(([slot, name]) => {
      const j = metrics[slot], dd = h('dd');
      hardwareParts.push(t => dd.replaceChildren(val(sensors[j], t.values[j]), h('small', {}, ' ' + unitOf(sensors[j]))));
      return h('div', { title: sensors[j].label }, h('dt', {}, name), dd);
    });
    root.append(h('article', { class: 'unit' }, h('h2', { title: info.device }, h('b', {}, part), deviceName(info.device)),
      h('div', { title: info.label }, h('div', { class: 'big' }, value, h('small', {}, info.unit)), range), h('dl', { class: 'facts' }, facts)));
  }
  root.hidden = !root.children.length;
}
function updateHardware() { for (const f of hardwareParts) f(live.last); }

// ----- Gravação -----
const draft = { name: '', ambient: '', minutes: Number(localStorage.getItem('minutos') ?? 10) };
let recorderMode = null, recParts = null, starting = false;

function renderRecorder() {
  const form = $('#recorder'), r = live.recording, mode = r ? 'on' : 'off';
  $('#rec-badge').hidden = !r;
  if (r) $('#rec-badge b').textContent = clock(r.elapsed);
  if (mode !== recorderMode) {
    recorderMode = mode;
    form.classList.toggle('active', !!r);
    r ? buildActive(form, r) : buildIdle(form);
  }
  if (r) {
    recParts.clock.textContent = clock(r.elapsed);
    recParts.info.textContent = (r.limit ? `Para sozinho em ${clock(Math.max(0, r.limit - r.elapsed))}` : 'Sem tempo definido') + `, ${num(r.samples)} ${r.samples === 1 ? 'leitura' : 'leituras'}`;
    recParts.workload.textContent = workloadText(r.workload) || 'Identificando o jogo ou teste…';
    if (r.limit) recParts.bar.style.width = Math.min(100, r.elapsed / r.limit * 100) + '%';
  } else recParts.start.disabled = starting || live.state !== 'connected';
}

function buildIdle(form) {
  const name = h('input', { value: draft.name, maxLength: 120, placeholder: 'Ex.: Antes da pasta térmica', oninput: e => { draft.name = e.target.value; } });
  const ambient = h('input', { value: draft.ambient, inputMode: 'decimal', placeholder: 'Opcional', oninput: e => { draft.ambient = e.target.value; e.target.removeAttribute('aria-invalid'); } });
  const segments = h('div', { class: 'segments', role: 'group', 'aria-label': 'Tempo de gravação' }, [[0, 'Livre'], [5, '5 min'], [10, '10 min'], [15, '15 min'], [30, '30 min']].map(([m, t]) =>
    h('button', { type: 'button', 'aria-pressed': String(m === draft.minutes), onclick: e => {
      draft.minutes = m;
      localStorage.setItem('minutos', m);
      for (const b of segments.children) b.setAttribute('aria-pressed', String(b === e.target));
    } }, t)));
  const start = h('button', { class: 'btn primary' }, 'Iniciar gravação');
  recParts = { start };
  form.replaceChildren(h('label', { class: 'field name' }, h('span', {}, 'Nome do registro'), name),
    h('label', { class: 'field ambient' }, h('span', {}, 'Ambiente'), h('div', { class: 'degrees' }, ambient)),
    h('div', { class: 'field' }, h('span', {}, 'Parar depois de'), segments), start);
  form.onsubmit = guard(async e => {
    e.preventDefault();
    if (starting) return;
    starting = true;
    try {
      const recording = await call('start', { name: draft.name, ambient: parseAmbient(ambient), limitSeconds: draft.minutes * 60 || null });
      live.recStart = Date.now() / 1000;
      draft.name = '';
      setRecording(recording);
    } finally { starting = false; renderRecorder(); }
  });
}

function buildActive(form, r) {
  // Aparece no lugar de "Iniciar gravação": o segundo clique de um clique duplo não pode encerrar tudo.
  const stop = h('button', { class: 'btn stop', disabled: true }, 'Parar e salvar');
  setTimeout(() => { stop.disabled = false; }, 1000);
  recParts = { clock: h('span'), info: h('span'), workload: h('span', { class: 'workload' }), bar: h('i') };
  form.replaceChildren(h('div', { class: 'clock' }, h('i', { class: 'dot' }), recParts.clock),
    h('div', { class: 'about' }, h('b', {}, r.name), recParts.info, recParts.workload, r.limit && h('div', { class: 'progress' }, recParts.bar)),
    stop);
  form.onsubmit = guard(async e => {
    e.preventDefault();
    if (stop.disabled) return;
    stop.disabled = true;
    let meta;
    try { meta = await call('stop'); }
    catch (error) { setRecording((await call('init')).recording); stop.disabled = false; throw error; }
    await finished(meta);
  });
}

function setRecording(r) {
  live.recording = r;
  if (r && live.recStart == null) live.recStart = Date.now() / 1000 - r.elapsed;
  if (!r) live.recStart = null;
  renderRecorder();
}

let finishedId = null;
async function finished(meta) {
  finishedId = meta.id; // ignora um aviso de andamento que chegue atrasado
  setRecording(null);
  toast('Registro salvo: ' + meta.name);
  if (view === 'monitor') await openRecord(meta.id);
  else if (view === 'records') await openRecords();
}

// ================= Registros =================
const picked = new Set();
async function openRecords() {
  const { sessions, unreadable } = await call('list');
  for (const id of picked) if (!sessions.some(s => s.id === id)) picked.delete(id);
  const root = $('#records');
  const compare = h('button', { class: 'btn primary', onclick: guard(() => {
    const [a, b] = sessions.filter(s => picked.has(s.id)).sort((x, y) => new Date(x.startedAt) - new Date(y.startedAt));
    return openCompare(a.id, b.id);
  }) });
  const refresh = () => {
    compare.disabled = picked.size !== 2;
    compare.textContent = picked.size === 2 ? 'Comparar os 2 marcados' : 'Marque 2 para comparar';
  };
  const cell = (s, slot) => {
    const x = s.highlights.find(q => q.slot === slot);
    return h('td', {}, x ? [num(x.stats.avg, 1) + ` ${x.unit} `, h('small', {}, 'máx. ' + num(x.stats.max, 1))] : '–');
  };
  const rows = sessions.map(s => h('tr', {},
    h('td', {}, h('input', { type: 'checkbox', checked: picked.has(s.id), 'aria-label': 'Marcar ' + s.name, onchange: e => {
      if (e.target.checked && picked.size >= 2) { e.target.checked = false; toast('A comparação usa dois registros. Desmarque um antes.'); return; }
      e.target.checked ? picked.add(s.id) : picked.delete(s.id);
      refresh();
    } })),
    h('td', { class: 'title' }, h('button', { onclick: guard(() => openRecord(s.id)) }, s.name), s.workload && h('div', {}, h('small', {}, workloadText(s.workload))), s.partial && h('div', {}, h('small', {}, 'Recuperado de uma gravação interrompida'))),
    h('td', {}, when(s.startedAt)), h('td', {}, duration(s.durationSeconds)), h('td', {}, s.ambient == null ? '–' : ambientText(s.ambient) + ' °C'),
    cell(s, 'gpuTemp'), cell(s, 'gpuHotspot'), cell(s, 'cpuTemp'),
    h('td', {}, h('div', { class: 'actions' }, h('button', { class: 'btn', onclick: guard(() => openRecord(s.id)) }, 'Abrir'), h('button', { class: 'btn danger', onclick: guard(() => remove(s)) }, 'Excluir')))));
  refresh();
  root.replaceChildren(
    h('div', { class: 'head' }, h('h1', {}, 'Registros'), h('button', { class: 'btn', onclick: guard(() => call('openFolder')) }, 'Abrir pasta'), sessions.length > 1 && compare),
    unreadable.length ? h('div', { class: 'notices' }, h('div', { class: 'notice warning' }, `Não foi possível ler: ${unreadable.join(', ')}`)) : '',
    sessions.length
      ? h('div', { class: 'list' }, h('table', {}, h('thead', {}, h('tr', {}, ['', 'Nome', 'Data', 'Duração', 'Ambiente', 'GPU (média)', 'Hotspot (média)', 'CPU (média)', ''].map(t => h('th', {}, t)))), h('tbody', {}, rows)))
      : h('div', { class: 'empty-state' }, h('h2', {}, 'Nenhum registro ainda'), h('p', {}, 'Grave uma sessão antes da manutenção e outra depois, com o mesmo jogo ou teste. As duas aparecem aqui para comparar.'),
        h('button', { class: 'btn primary', onclick: () => show('monitor') }, 'Ir para a gravação')));
  show('records');
}

async function remove(meta) {
  if (!await confirmDialog('Excluir este registro?', `“${meta.name}” vai para a Lixeira do Windows.`, 'Excluir')) return;
  await call('delete', { id: meta.id });
  picked.delete(meta.id);
  toast('Registro enviado para a Lixeira');
  await openRecords();
}

// ----- Um registro -----
const recordSelection = new Selection('grafico-registro');
let recordBoard = null, recordTable = null, recordId = null;
async function openRecord(id) {
  const { meta, data } = await call('load', { id });
  const root = $('#record'), series = new Map(data.series.map(s => [s.info.key, s]));
  let saved = { name: meta.name, note: meta.note, ambient: meta.ambient };
  const name = h('input', { value: meta.name, maxLength: 120 });
  const note = h('input', { value: meta.note, maxLength: 2000, placeholder: 'Ex.: Pasta nova, FurMark por 10 minutos' });
  const ambient = h('input', { value: ambientText(meta.ambient), inputMode: 'decimal', placeholder: 'Opcional' });
  const save = guard(async () => {
    const next = { name: name.value.trim() || saved.name, note: note.value.trim(), ambient: parseAmbient(ambient) };
    name.value = next.name;
    if (JSON.stringify(next) === JSON.stringify(saved)) return;
    await call('update', { id, ...next });
    saved = next;
    toast('Alterações salvas');
  });
  for (const i of [name, note, ambient]) {
    i.addEventListener('change', save);
    i.addEventListener('keydown', e => { if (e.key === 'Enter') i.blur(); });
  }

  const charts = h('div', { class: 'board' }), list = h('div', { class: 'sensors' });
  const tiles = meta.highlights.filter(x => TEMP_SLOTS.includes(x.slot)).map(x => h('div', { class: 'tile' }, h('h3', {}, SLOT_NAMES[x.slot]),
    h('div', { class: 'value' }, num(x.stats.avg, 1), h('small', {}, ` ${x.unit} em média`)),
    h('div', { class: 'range' }, 'mín. ', h('b', {}, num(x.stats.min, 1)), '  máx. ', h('b', {}, num(x.stats.max, 1)))));
  root.replaceChildren(
    h('div', { class: 'head' }, h('button', { class: 'btn', onclick: guard(openRecords) }, '← Registros'), h('h1', {}, 'Registro'),
      h('button', { class: 'btn danger', onclick: guard(() => remove({ id, name: saved.name })) }, 'Excluir'),
      h('button', { class: 'btn', onclick: guard(async () => { const p = await call('export', { id }); if (p) toast('Planilha salva em ' + p); }) }, 'Exportar CSV'),
      h('button', { class: 'btn primary', onclick: guard(() => openCompare(null, id)) }, 'Comparar com outro')),
    h('div', { class: 'meta' }, h('label', { class: 'field title' }, h('span', {}, 'Nome do registro'), name),
      h('label', { class: 'field' }, h('span', {}, 'Ambiente'), h('div', { class: 'degrees' }, ambient)),
      h('label', { class: 'field note' }, h('span', {}, 'Observação'), note)),
    h('p', { class: 'facts-line' }, `${when(meta.startedAt)}, ${duration(meta.durationSeconds)} de gravação, ${num(meta.sensorCount)} sensores, ${num(meta.sampleCount)} leituras`, meta.workload && [h('br'), workloadText(meta.workload)]),
    meta.gaps || meta.partial ? h('div', { class: 'notices' },
      meta.partial && h('div', { class: 'notice warning' }, 'O programa foi interrompido durante esta gravação. Aqui está o que tinha sido salvo até então.'),
      meta.gaps > 0 && h('div', { class: 'notice' }, `A leitura dos sensores ficou ${duration(meta.gapSeconds)} fora do ar. Esse trecho aparece vazio no gráfico e não entra na média.`)) : '',
    h('div', { class: 'tiles' }, tiles), h('div', { class: 'split' }, charts, list));
  recordId = id;
  show('record');

  recordBoard?.destroy();
  recordBoard = new Board(charts, { onRemove: key => pick(key) });
  const table = recordTable = new SensorTable(list, [{ title: 'Mín.' }, { title: 'Média', strong: true }, { title: 'Máx.' }], key => pick(key));
  table.setSensors(data.series.map(s => s.info));
  for (const s of data.series) table.setRow(s.info.key, [val(s.info, s.stats?.min), full(s.info, s.stats?.avg, true), val(s.info, s.stats?.max)]);
  recordSelection.ensure(k => series.get(k)?.info, defaultKeys(data.series, meta.highlights));
  const draw = () => {
    table.mark(recordSelection.colors);
    recordBoard.set(data.times, [...recordSelection.colors].filter(([k]) => series.has(k)).map(([key, color]) => ({ id: key, color, ...series.get(key) })));
  };
  const pick = key => { if (recordSelection.toggle(key, k => series.get(k)?.info)) draw(); };
  draw();
}

/** Destaques anteriores à versão 1.2.0 não guardam a chave do sensor; localiza pelo nome e pela peça. */
function defaultKeys(series, highlights) {
  const keys = DEFAULT_CHART.map(slot => {
    const x = highlights.find(q => q.slot === slot);
    return x && series.find(s => x.key ? s.info.key === x.key : s.info.label === x.label && s.info.unit === x.unit && slot.startsWith(s.info.hardware))?.info.key;
  }).filter(Boolean);
  if (keys.length || !series.length) return keys;
  return [(series.find(s => s.info.type === 'temp') ?? series[0]).info.key];
}

// ================= Comparar =================
const chosen = { before: null, after: null };
let compareBoard = null, compareTable = null, compareRun = 0;
async function openCompare(before, after) {
  const { sessions } = await call('list');
  const exists = id => sessions.some(s => s.id === id);
  if (before !== undefined || after !== undefined) { chosen.before = before ?? null; chosen.after = after ?? null; }
  if (!exists(chosen.after)) chosen.after = null;
  if (!exists(chosen.before)) chosen.before = null;
  // Sem escolha, sugere os dois mais recentes (a lista vem do mais novo para o mais antigo).
  chosen.after ??= sessions.find(s => s.id !== chosen.before)?.id ?? null;
  if (!chosen.before) {
    const at = sessions.findIndex(s => s.id === chosen.after);
    chosen.before = (sessions[at + 1] ?? sessions.find(s => s.id !== chosen.after))?.id ?? null;
  }

  const root = $('#compare');
  if (sessions.length < 2) {
    root.replaceChildren(h('div', { class: 'empty-state' }, h('h2', {}, 'A comparação precisa de dois registros'),
      h('p', {}, sessions.length ? 'Você já tem um. Grave o segundo depois da manutenção, com o mesmo jogo ou teste e o mesmo tempo.' : 'Grave uma sessão antes da manutenção e outra depois, com o mesmo jogo ou teste e o mesmo tempo.'),
      h('button', { class: 'btn primary', onclick: () => show('monitor') }, 'Ir para a gravação')));
    show('compare');
    return;
  }

  const output = h('div');
  const side = (which, title, color) => {
    const about = h('p'), ambient = h('input', { inputMode: 'decimal', placeholder: 'Opcional' });
    const select = h('select', { onchange: guard(async () => { chosen[which] = select.value; fill(); await run(); }) },
      sessions.map(s => h('option', { value: s.id }, `${s.name} (${when(s.startedAt)})`)));
    const current = () => sessions.find(s => s.id === chosen[which]);
    const fill = () => {
      const s = current();
      select.value = s.id;
      ambient.value = ambientText(s.ambient);
      ambient.removeAttribute('aria-invalid');
      about.textContent = duration(s.durationSeconds) + ' de gravação' + (s.workload ? '. ' + workloadText(s.workload) : '') + (s.note ? '. ' + s.note : '');
    };
    ambient.addEventListener('change', guard(async () => {
      const s = current(), value = parseAmbient(ambient);
      if (value === s.ambient) return;
      Object.assign(s, await call('update', { id: s.id, name: s.name, note: s.note, ambient: value }));
      sides.forEach(x => x.fill());
      await run();
    }));
    ambient.addEventListener('keydown', e => { if (e.key === 'Enter') ambient.blur(); });
    const el = h('div', { class: 'side' }, h('h2', {}, title),
      h('label', { class: 'field' }, h('span', {}, 'Registro'), select),
      h('label', { class: 'field' }, h('span', {}, 'Ambiente'), h('div', { class: 'degrees' }, ambient)), about);
    el.style.setProperty('--side', color);
    return { fill, el };
  };
  const sides = [side('before', 'Antes', BEFORE), side('after', 'Agora', AFTER)];
  const swap = h('button', { class: 'swap', title: 'Inverter antes e agora', 'aria-label': 'Inverter antes e agora', onclick: guard(async () => {
    [chosen.before, chosen.after] = [chosen.after, chosen.before];
    sides.forEach(s => s.fill());
    await run();
  }) }, '⇄');
  root.replaceChildren(h('div', { class: 'versus' }, sides[0].el, swap, sides[1].el), output);
  sides.forEach(s => s.fill());

  const run = async () => {
    const ticket = ++compareRun;
    if (chosen.before === chosen.after) {
      compareBoard?.destroy();
      output.replaceChildren(h('div', { class: 'notice' }, 'Escolha dois registros diferentes para comparar.'));
      return;
    }
    const data = await call('compare', { before: chosen.before, after: chosen.after });
    if (ticket === compareRun) renderComparison(output, data);
  };
  show('compare');
  await run();
}

const VERDICTS = { better: '▼ Melhorou', worse: '▲ Piorou', same: '= Sem mudança relevante' };
let compareSensor = null;
function renderComparison(root, { result, before, after }) {
  const { rows } = result, byKey = new Map(rows.map(r => [r.key, r]));
  const bySlot = new Map(rows.filter(r => r.slot).map(r => [r.slot, r]));
  const adjusted = rows.some(r => r.adjusted);

  const cards = TEMP_SLOTS.filter(s => bySlot.has(s)).map(slot => {
    const r = bySlot.get(slot), main = r.adjusted ?? r.delta, line = (t, d) => [h('dt', {}, t), h('dd', {}, d)];
    return h('button', { class: 'result', title: 'Ver no gráfico', onclick: () => pick(r.key, true) }, h('h3', {}, SLOT_NAMES[slot]),
      h('div', { class: 'delta' }, signed(r.info, main.avg), h('small', {}, ' ' + r.info.unit)),
      h('div', {}, h('span', { class: 'verdict ' + r.verdict }, VERDICTS[r.verdict]), r.adjusted && h('span', { class: 'how' }, ', descontando o ambiente')),
      h('dl', {}, r.adjusted ? line('Diferença medida', `${signed(r.info, r.delta.avg)} ${r.info.unit}`) : [],
        line('Média', `${val(r.info, r.before.avg)} → ${val(r.info, r.after.avg)} ${r.info.unit}`),
        line('Máxima', `${val(r.info, r.before.max)} → ${val(r.info, r.after.max)} ${r.info.unit}`),
        line('Mínima', `${val(r.info, r.before.min)} → ${val(r.info, r.after.min)} ${r.info.unit}`)));
  });

  const charts = h('div', { class: 'board' }), list = h('div', { class: 'sensors' });
  const missing = (title, items) => items.length ? h('details', { class: 'missing' }, h('summary', {}, `${title} (${items.length})`),
    h('ul', {}, items.map(i => h('li', {}, `${i.device}: ${i.label}`)))) : '';
  root.replaceChildren(h('div', { class: 'results' }, cards),
    result.notices.length ? h('div', { class: 'notices' }, result.notices.map(n => h('div', { class: 'notice ' + n.level }, n.text))) : '',
    h('div', { class: 'split' }, charts, h('div', {}, list, missing('Sensores só no registro de antes', result.onlyBefore), missing('Sensores só no registro de agora', result.onlyAfter))));

  const columns = [{ title: 'Antes', hint: 'Média do registro de antes' }, { title: 'Agora', hint: 'Média do registro de agora' },
    { title: 'Dif. mín.', hint: 'Diferença entre os valores mínimos' }, { title: 'Dif. média', hint: 'Diferença entre as médias', strong: true }, { title: 'Dif. máx.', hint: 'Diferença entre os valores máximos' }];
  if (adjusted) columns.push({ title: 'Dif. ajustada', hint: 'Diferença entre as médias, descontando a mudança do ambiente', strong: true });
  const table = compareTable = new SensorTable(list, columns, key => pick(key), 'temp');
  table.setSensors(rows.map(r => r.info));
  for (const r of rows) {
    const verdict = r.verdict === 'better' || r.verdict === 'worse' ? r.verdict : 'plain';
    const cells = [val(r.info, r.before.avg, true), full(r.info, r.after.avg, true), signed(r.info, r.delta.min),
      { text: signed(r.info, r.delta.avg), class: r.adjusted ? 'plain' : verdict }, signed(r.info, r.delta.max)];
    if (adjusted) cells.push({ text: r.adjusted ? signed(r.info, r.adjusted.avg) : '–', class: r.adjusted ? verdict : 'plain' });
    table.setRow(r.key, cells);
  }

  compareBoard?.destroy();
  compareBoard = new Board(charts);
  const oldSeries = new Map(before.series.map(s => [s.info.key, s])), newSeries = new Map(after.series.map(s => [s.info.key, s]));
  const pick = (key, scroll) => {
    const r = byKey.get(key);
    if (!r) return;
    compareSensor = key;
    table.mark(new Map([[key, AFTER]]));
    const a = oldSeries.get(r.keyBefore), b = newSeries.get(key);
    const [x, ya, yb] = uPlot.join([[before.times, a.values], [after.times, b.values]]);
    compareBoard.set(x, [
      { id: 'antes:' + key, info: r.info, color: BEFORE, label: 'Antes', values: ya, stats: r.before },
      { id: 'agora:' + key, info: r.info, color: AFTER, label: 'Agora', values: yb, stats: r.after }]);
    const title = charts.querySelector('h3');
    title.replaceChildren(r.slot ? SLOT_NAMES[r.slot] : r.info.label, h('span', {}, unitOf(r.info) ? ` em ${unitOf(r.info)}` : ''));
    title.title = r.info.device + '\n' + r.info.label;
    if (scroll) charts.scrollIntoView({ block: 'nearest', behavior: 'smooth' });
  };
  const first = byKey.has(compareSensor) ? compareSensor : (bySlot.get('gpuTemp') ?? bySlot.get('cpuTemp') ?? rows[0])?.key;
  if (first) pick(first);
  else charts.replaceWith(h('div', { class: 'notice' }, 'Os dois registros não têm nenhum sensor em comum.'));
}

// ================= Configurações =================
const setup = { version: '', settings: null, update: null };
function updateText(u) {
  if (!u) return document.body.dataset.demo ? 'A demonstração não procura atualizações.' : 'Esta cópia não foi instalada pelo instalador, então não se atualiza sozinha.';
  return {
    idle: 'Ainda não procurou atualizações.', checking: 'Procurando atualizações…', upToDate: 'Você está na versão mais recente.',
    downloading: `Baixando a versão ${u.version}… ${u.percent}%`, failed: u.error,
    ready: `A versão ${u.version} está pronta. ` + (setup.settings.autoUpdate ? 'Ela entra quando você sair do programa ou agora, se reiniciar.' : 'Reinicie para instalar.'),
  }[u.phase];
}
function renderUpdate() {
  const u = setup.update, box = $('#update-row');
  $('#update-badge').hidden = u?.phase !== 'ready';
  if (!box) return;
  const busy = u?.phase === 'checking' || u?.phase === 'downloading';
  box.replaceChildren(h('div', {}, h('b', {}, 'Versão ' + setup.version), h('p', { role: 'status' }, updateText(u))),
    h('div', { class: 'row' }, h('button', { class: 'btn', onclick: guard(() => call('openReleases')) }, 'Ver novidades'),
      u?.phase === 'ready' ? h('button', { class: 'btn primary', onclick: guard(() => call('applyUpdate')) }, 'Reiniciar e atualizar')
        : u && h('button', { class: 'btn', disabled: busy, onclick: guard(() => call('checkUpdate')) }, 'Procurar atualização')));
}
async function openSettings() {
  Object.assign(setup, await call('settings'));
  const option = (key, title, text) => {
    const input = h('input', { type: 'checkbox', role: 'switch', checked: setup.settings[key], onchange: guard(async () => {
      try { Object.assign(setup, await call('saveSettings', { [key]: input.checked })); }
      finally { input.checked = setup.settings[key]; renderUpdate(); }
    }) });
    return h('label', { class: 'option' }, h('div', {}, h('b', {}, title), h('p', {}, text)), input);
  };
  $('#settings').replaceChildren(h('div', { class: 'head' }, h('h1', {}, 'Configurações')), h('div', { class: 'options' },
    option('keepInBackground', 'Continuar em segundo plano ao fechar', 'O X só esconde a janela: o HWBench fica ao lado do relógio e a gravação não para. Para encerrar, clique com o botão direito no ícone e escolha Sair.'),
    option('autoUpdate', 'Atualizar automaticamente', 'Procura versões novas no GitHub, baixa e instala quando você sai do programa. Nunca interrompe uma gravação.'),
    h('div', { class: 'option', id: 'update-row' })));
  renderUpdate();
  show('settings');
}
$('#update-badge').addEventListener('click', guard(openSettings));

// ================= Pausa em segundo plano =================
/** O que a tela atual tem de próprio: o quadro de gráficos e a tabela. */
const viewParts = () => ({ monitor: [liveBoard, liveTable], record: [recordBoard, recordTable], compare: [compareBoard, compareTable] })[view] ?? [];

/**
 * Chamada pelo C# antes de fechar o navegador com a janela escondida. Devolve o necessário para refazer a tela,
 * ou nada se houver algo que não dá para refazer; nesse caso o navegador continua aberto.
 */
window.pageState = () => {
  const [board, table] = viewParts(), field = document.activeElement;
  const typing = field?.matches('input:not([type=checkbox], [type=search])') && !field.closest('#recorder');
  if (early || busy() || typing || $('#dialog').open || board?.zoomed || document.querySelector('main > section:not([hidden]) details[open]')) return null;
  return {
    view, recordId, compareSensor, chosen, draft, picked: [...picked], live: liveTable.state,
    liveColors: [...liveSelection.colors], recordColors: [...recordSelection.colors],
    table: table?.state, focused: board?.focused, scroll: $('main').scrollTop,
  };
};

async function restorePage(p) {
  picked.clear();
  for (const id of p.picked) picked.add(id);
  Object.assign(chosen, p.chosen);
  compareSensor = p.compareSensor;
  liveTable.restore(p.live);
  if (p.view === 'records') await openRecords();
  else if (p.view === 'record') await openRecord(p.recordId);
  else if (p.view === 'compare') await openCompare();
  else if (p.view === 'settings') await openSettings();
  const [board, table] = viewParts();
  if (p.view !== 'monitor') table?.restore(p.table);
  board?.focus(p.focused);
  $('main').scrollTop = p.scroll;
}

// ================= Início =================
on('update', u => { setup.update = u; renderUpdate(); });
on('state', setState);
on('catalog', setCatalog);
on('tick', onTick);
on('recording', r => { if (r ? r.id !== finishedId : live.recording) setRecording(r); });
on('autoStopped', guard(finished));
on('error', text => toast(text, true));

const first = await call('init', { full: true });
const page = first.page;
if (page) {
  Object.assign(draft, page.draft);
  liveSelection.colors = new Map(page.liveColors);
  recordSelection.colors = new Map(page.recordColors);
}
if (first.demo) { document.body.dataset.demo = '1'; $('#demo-badge').hidden = false; }
setCatalog(first.catalog);
if (first.catalog && first.last) {
  live.times = first.history.times.map(t => t / 1000);
  first.catalog.sensors.forEach((s, i) => live.buffers.set(s.key, first.history.values[i]));
  live.last = first.last;
}
setRecording(first.recording);
setState(first.state);
const waiting = early.filter(t => t.time > (first.last?.time ?? 0));
early = null;
waiting.forEach(onTick);
drawLive();
if (page) await guard(restorePage)(page);
if (first.finished) await guard(finished)(first.finished);
Object.assign(setup, await call('settings')); // a busca pode ter terminado antes de a tela abrir
renderUpdate();
