/** Cria um elemento. Textos entram como texto puro, nunca como HTML. */
export function h(tag, props = {}, ...children) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props ?? {})) {
    if (v == null || v === false) continue;
    if (k.startsWith('on')) e.addEventListener(k.slice(2), v);
    else if (k === 'class') e.className = v;
    else if (k === 'style') Object.assign(e.style, v);
    else if (k in e && !k.startsWith('aria')) e[k] = v;
    else e.setAttribute(k, v === true ? '' : v);
  }
  e.append(...children.flat().filter(c => c != null && c !== false));
  return e;
}
export const $ = s => document.querySelector(s);

// ---------- Ponte com o C# ----------
const pending = new Map(), listeners = new Map();
let nextId = 1;
export const busy = () => pending.size > 0;
export const on = (type, fn) => listeners.set(type, fn);
export function call(cmd, args = {}) {
  return new Promise((resolve, reject) => {
    const id = nextId++;
    pending.set(id, { resolve, reject });
    window.chrome.webview.postMessage({ id, cmd, args });
  });
}
window.chrome.webview.addEventListener('message', ({ data: m }) => {
  if (m.type !== 'reply') return listeners.get(m.type)?.(m.data);
  const p = pending.get(m.id);
  pending.delete(m.id);
  if (m.ok) p?.resolve(m.data); else p?.reject(new Error(m.error));
});

// ---------- Formatação ----------
const formats = new Map();
export function num(v, digits = 0) {
  if (!formats.has(digits)) formats.set(digits, new Intl.NumberFormat('pt-BR', { minimumFractionDigits: digits, maximumFractionDigits: digits }));
  const s = formats.get(digits).format(Math.abs(v));
  return v < 0 && /[1-9]/.test(s) ? '−' + s : s;
}
const isFlag = i => /^(yes\/no|sim\/não)$/i.test(i.unit);
export function digits(info) {
  if (['RPM', 'MHz', 'MB', 'T'].includes(info.unit)) return 0;
  if (info.unit === 'V' || info.type === 'volt') return 3;
  return 1;
}
export function unitOf(info) { return isFlag(info) ? '' : info.unit; }
/** Valor sem unidade. `avg` importa para sensores Sim/Não: a média vira porcentagem do tempo. */
export function val(info, v, avg = false) {
  if (v == null) return '–';
  if (isFlag(info)) return avg ? num(v * 100) + '%' : v ? 'Sim' : 'Não';
  return num(v, digits(info));
}
export function full(info, v, avg = false) {
  const u = unitOf(info);
  return v == null ? '–' : val(info, v, avg) + (u ? (u === '%' ? '' : '\u00a0') + u : '');
}
export function signed(info, v) {
  if (v == null) return '–';
  const scale = isFlag(info) ? 100 : 1, d = isFlag(info) ? 0 : digits(info);
  const s = num(v * scale, d);
  return (/[1-9]/.test(s) && v > 0 ? '+' : '') + s + (isFlag(info) ? '%' : '');
}
export function clock(s) {
  s = Math.max(0, Math.floor(s + 1e-6));
  const p = n => String(n).padStart(2, '0'), hh = Math.floor(s / 3600);
  return (hh ? hh + ':' + p(Math.floor(s / 60) % 60) : Math.floor(s / 60)) + ':' + p(s % 60);
}
export function duration(s) {
  s = Math.round(s);
  if (s >= 3600) return `${Math.floor(s / 3600)} h ${Math.floor(s / 60) % 60} min`;
  return s >= 60 ? `${Math.floor(s / 60)} min${s % 60 ? ` ${s % 60} s` : ''}` : `${s} s`;
}
export const when = iso => new Date(iso).toLocaleString('pt-BR', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
/** "GPU [#0]: AMD Radeon RX 7600: " vira "AMD Radeon RX 7600". */
export const deviceName = d => d.replace(/^(CPU|GPU|dGPU|iGPU) \[#\d+\]:\s*/, '').replace(/:\s*$/, '') || d;
export const shortDevice = d => d.replace(/ \[#\d+\]:.*$/, '').replace(/:.*$/, '');

/** Lê "25,5" ou "25.5". Vazio é nulo; texto inválido lança erro. */
export function parseAmbient(input) {
  const text = input.value.trim().replace(/\s*°?\s*c?$/i, '').replace(',', '.').replace('−', '-');
  const v = text === '' ? null : Number(text);
  const ok = v === null || (Number.isFinite(v) && v >= -20 && v <= 60);
  input.setAttribute('aria-invalid', String(!ok));
  if (!ok) { input.focus(); throw new Error('Digite a temperatura ambiente em graus, por exemplo 25,5.'); }
  return v;
}
export const ambientText = v => v == null ? '' : num(v, v % 1 ? 1 : 0);

const WORKLOADS = { game: 'Jogo', stressTest: 'Teste de estresse', program: 'Programa' };
/** "Jogo: Elden Ring". Vazio se nada foi identificado. */
export const workloadText = w => w ? `${WORKLOADS[w.kind]}: ${w.name}` : '';

// ---------- Avisos ----------
export function toast(text, error = false) {
  for (const old of $('#toasts').children) if (old.textContent === text) old.remove();
  const t = h('div', { class: 'toast' + (error ? ' error' : '') }, text);
  $('#toasts').append(t);
  setTimeout(() => t.remove(), error ? 9000 : 4500);
}
export const guard = fn => async (...a) => { try { return await fn(...a); } catch (e) { toast(e.message, true); } };
export function confirmDialog(title, text, action) {
  const d = $('#dialog');
  return new Promise(resolve => {
    d.returnValue = '';
    d.replaceChildren(h('h2', {}, title), h('p', {}, text), h('div', { class: 'row' },
      h('button', { class: 'btn', autofocus: true, onclick: () => d.close() }, 'Cancelar'),
      h('button', { class: 'btn stop', onclick: () => d.close('ok') }, action)));
    d.onclose = () => resolve(d.returnValue === 'ok');
    d.showModal();
  });
}
