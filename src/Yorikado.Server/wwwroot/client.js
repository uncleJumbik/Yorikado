import { operatorPost } from './auth.js';

import { setupShifts } from './shifts.js';
import { setupPricing } from './pricing.js';

const desk = document.body.dataset.view === 'desk';
// Bind the entire document to one server-approved ID. Never retarget an in-flight command.
const stationId = desk ? document.body.dataset.station : '07';
const api = (desk ? '/api/desk/' : '/api/stations/') + stationId;
const selector = document.querySelector('#station-select');
const byId = id => document.getElementById(id);
const dialog = document.querySelector('dialog');
const phase = { free: 'Свободна', issued: 'Код выдан', active: 'Занята' };
const localTime = new Intl.DateTimeFormat('ru-RU', { hour: '2-digit', minute: '2-digit' });

let leaving = false;
function login() {
  leaving = true;
  pending = state = null;
  generation++;
  for (const modal of document.querySelectorAll('dialog[open]')) modal.close();
  document.body.hidden = true;
  location.replace('/login');
}

let state;
let pending;
let online = false;
let syncedAt = 0;
let reading = false;
let sending = false;
let generation = 0;
let lastClick = -Infinity;

const shifts = desk ? setupShifts(login) : null;
const pricing = desk ? setupPricing(api, login, next => {
  if (leaving || !state || state.tariff.revision > next.revision) return;
  generation++;
  state.tariff = next;
  pricing.render(next);
  refresh();
}) : null;

function connection(available) {
  online = available;
  const connected = online && (!desk || state?.stationOnline);
  const indicator = byId('connection');
  const label = !online ? 'Нет связи с сервером' : connected ? 'На связи' : 'Станция не на связи';
  if (indicator.textContent !== label) {
    indicator.textContent = label;
    indicator.className = connected ? 'online' : 'offline';
  }
  const disabled = !online || !!pending;
  byId('apply').disabled = disabled;
  if (desk) {
    shifts.update(!disabled && !leaving, state?.shiftRevision);
    pricing.enable(!disabled && !leaving);
    selector.disabled = !!pending || leaving;
    byId('choices').disabled = disabled;
    byId('end').disabled = disabled;
    byId('confirm').disabled = disabled;
  } else {
    byId('code').disabled = disabled;
  }
}

function tick() {
  if (!state || state.status === 'free') return;
  const end = state.endsAtUtc || state.codeExpiresAtUtc;
  const ms = Date.parse(end) - Date.parse(state.serverNowUtc) - (performance.now() - syncedAt);
  const left = Math.max(0, Math.ceil(ms / 1000));
  const parts = [Math.floor(left / 60) % 60, left % 60];
  if (state.status === 'active') parts.unshift(Math.floor(left / 3600));
  const time = parts.map(n => String(n).padStart(2, '0')).join(':');
  for (const node of document.querySelectorAll('[data-countdown]')) {
    if (node.textContent !== time) node.textContent = time;
  }
  if (left === 0 && online) byId('apply').disabled = true;
}

function renderEvents(events) {
  const log = byId('events');
  log.replaceChildren();
  if (!events.length) {
    const empty = document.createElement('li');
    empty.className = 'empty';
    empty.textContent = 'Событий пока нет';
    log.append(empty);
  }
  for (const event of events) {
    const titles = {
      issue: 'Выдан код на ' + event.minutes + ' мин',
      redeem: 'Начало сеанса',
      extend: 'Добавлено ' + event.minutes + ' мин',
      end: 'Сеанс завершён',
      cancelled: 'Код отменён',
      expired: 'Время истекло',
      code_expired: 'Срок кода истёк'
    };
    const row = document.createElement('li');
    const time = document.createElement('time');
    const date = new Date(event.atUtc);
    time.dateTime = event.atUtc;
    time.textContent = localTime.format(date);
    time.title = date.toLocaleString('ru-RU');
    row.append(titles[event.action], time);
    log.append(row);
  }
}

function renderDesk(previous) {
  const active = state.status === 'active';
  const free = state.status === 'free';
  byId('phase').textContent = phase[state.status];
  byId('phase').className = state.status;
  byId('issued-code').textContent = state.code ?? '';
  byId('duration').hidden = !active && !free;
  byId('duration').classList.toggle('extend', active);
  byId('action-title').textContent = active ? 'Продлить сеанс' : 'Выдать время';
  byId('apply').textContent = active ? 'Продлить' : 'Выдать код';
  byId('hint').hidden = !free;
  byId('end').hidden = free;
  byId('end').textContent = active ? 'Завершить сеанс' : 'Отменить код';
  if (previous?.status !== state.status) {
    byId('duration').elements.minutes.value = active ? '30' : '60';
  }
  pricing.render(state.tariff, true);
  renderEvents(state.events);
}

function accept(next) {
  if (next.stationId !== stationId) throw new Error();
  const previous = state;
  state = next;
  syncedAt = performance.now();
  connection(true);
  tick();
  if (previous?.revision === state.revision && previous.sessionId === state.sessionId) {
    if (desk && previous.tariff.revision !== next.tariff.revision) {
      pricing.render(next.tariff);
      byId('feedback').textContent = 'Цена изменилась. Проверьте сумму перед подтверждением.';
    }
    return;
  }

  dialog?.close();
  byId('feedback').textContent = '';
  for (const id of ['free', 'active', 'issued']) {
    if (byId(id)) byId(id).hidden = state.status !== id;
  }
  for (const node of document.querySelectorAll('[data-minutes]')) node.textContent = state.minutes;
  if (state.endsAtUtc) {
    const date = new Date(state.endsAtUtc);
    const nextDay = date.toDateString() !== new Date(state.serverNowUtc).toDateString();
    document.querySelector('[data-deadline]').textContent = localTime.format(date)
      + (nextDay ? ', ' + date.toLocaleDateString('ru-RU') : '');
  }
  if (desk) renderDesk(previous);
  else {
    byId('code').value = '';
    if (state.status === 'issued') byId('code').focus();
  }
}

async function refresh() {
  if (leaving) return;
  if (pending) return send();
  if (reading) return;
  reading = true;
  const token = generation;
  try {
    const response = await fetch(api, { cache: 'no-store', signal: AbortSignal.timeout(3500) });
    if (desk && response.status === 401) return login();
    if (!response.ok) throw new Error();
    const next = await response.json();
    // Discard a poll that started before the operator submitted a command.
    if (token === generation) accept(next);
  } catch {
    if (token === generation) connection(false);
  } finally {
    reading = false;
  }
}

function submit(action, params = {}) {
  if (leaving || !online || pending || !state) return;
  // Prevent a fast double-click from creating a second extension after a quick response.
  if (action === 'extend' && performance.now() - lastClick < 900) return;
  if (action === 'extend') lastClick = performance.now();
  generation++;
  pending = { operationId: crypto.randomUUID(), expectedRevision: state.revision,
    sessionId: state.sessionId, action, ...params };
  byId('feedback').textContent = '';
  connection(online);
  send();
}

async function send() {
  if (sending) return;
  sending = true;
  try {
    const path = api + '/commands';
    const response = desk ? await operatorPost(path, pending) : await fetch(path, {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(pending), signal: AbortSignal.timeout(3500)
    });
    if (leaving) return;
    if (desk && response.status === 401) return login();
    if (desk && response.status === 403) {
      // The command was denied, but the operator may still be signed in.
      pending = null;
      connection(false);
      await refresh();
      byId('feedback').textContent = 'Команда отклонена. Проверьте состояние станции и повторите действие.';
      return;
    }
    if (response.status >= 500) throw new Error();
    const reply = await response.json();
    pending = null;
    accept(reply.state);
    if (!response.ok) {
      const messages = {
        invalid_code: 'Неверный код. Проверьте цифры и попробуйте ещё раз.',
        stale_tariff: 'Цена изменилась. Проверьте сумму и подтвердите ещё раз.'
      };
      byId('feedback').textContent = messages[reply.error] || 'Состояние изменилось. Проверьте сеанс перед повтором.';
      if (!desk) byId('code').select();
    }
  } catch {
    // A lost response is ambiguous. Retry the identical operation ID on the next poll.
    connection(false);
  } finally {
    sending = false;
  }
}

if (desk) {
  selector.value = stationId;
  if (document.body.dataset.mode === 'paired') {
    document.title += ' · ' + stationId;
    selector.onchange = () => {
      const chosen = selector.value;
      if (leaving || pending || !chosen || !Array.from(selector.options).some(option => option.value === chosen)) {
        selector.value = stationId;
        return;
      }
      leaving = true;
      generation++;
      connection(false);
      location.assign('/?station=' + chosen);
    };
  }
  window.addEventListener('pagehide', () => { document.body.hidden = true; });
  window.addEventListener('pageshow', event => { if (event.persisted) location.reload(); });
  byId('sign-out').onclick = async () => {
    leaving = true;
    generation++;
    pending = null;
    connection(false);
    byId('sign-out').disabled = true;
    try {
      const result = await operatorPost('/api/auth/logout');
      if (result.ok || result.status === 401) return login();
    } catch { /* The operator must know if revocation was not confirmed. */ }
    leaving = false;
    byId('sign-out').disabled = false;
    byId('feedback').textContent = 'Выход не подтверждён. Проверьте связь и попробуйте ещё раз.';
    refresh();
  };
  byId('duration').onsubmit = event => {
    event.preventDefault();
    const minutes = Number(event.currentTarget.elements.minutes.value);
    submit(state.status === 'free' ? 'issue' : 'extend', { minutes, tariffRevision: pricing.revision });
  };
  byId('end').onclick = () => {
    const active = state.status === 'active';
    byId('question').textContent = active ? `Завершить сеанс на станции ${stationId}?` : `Отменить код для станции ${stationId}?`;
    byId('consequence').textContent = active
      ? 'Остаток времени сгорит. Гостю понадобится новый код.'
      : 'Гость больше не сможет войти по этому коду.';
    byId('confirm').textContent = active ? 'Завершить' : 'Отменить код';
    dialog.showModal();
  };
  byId('cancel').onclick = () => dialog.close();
  byId('confirm').onclick = () => { dialog.close(); submit('end'); };
} else {
  byId('redeem').onsubmit = event => {
    event.preventDefault();
    submit('redeem', { code: byId('code').value });
  };
}

window.addEventListener('online', refresh);
document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh(); });
setInterval(refresh, 1500);
setInterval(tick, 250);
refresh();
