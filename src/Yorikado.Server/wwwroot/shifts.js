import { operatorPost } from './auth.js';
import { price } from './pricing.js';

const byId = id => document.getElementById(id);
const endpoint = '/api/desk/shift';
const stamp = date => new Date(date).toLocaleString('ru-RU', { dateStyle: 'short', timeStyle: 'medium' });

function cell(tag, text) {
  const node = document.createElement(tag);
  node.textContent = text;
  return node;
}

function amount(row, label) {
  const td = cell('td', price(row.amountKopecks));
  td.dataset.kopecks = row.amountKopecks;
  td.dataset.label = label;
  if (row.stationId) {
    td.dataset.station = row.stationId;
    td.dataset.action = row.action;
  }
  td.append(cell('small', row.count + ' оп. · ' + row.minutes + ' мин'));
  return td;
}

function subtotal(rows) {
  const total = { count: 0, minutes: 0, amountKopecks: 0 };
  for (const row of rows) {
    for (const key of Object.keys(total)) total[key] += row[key];
  }
  return total;
}

function line(label, issue, extend, total) {
  const tr = document.createElement('tr');
  const th = cell('th', label);
  th.scope = 'row';
  const last = amount(total, 'Всего');
  if (label === 'Итого') last.id = 'shift-total';
  tr.append(th, amount(issue, 'Выдачи'), amount(extend, 'Продления'), last);
  return tr;
}

function entry(item) {
  const li = document.createElement('li');
  const title = 'ПК ' + item.stationId + (item.action === 'issue' ? ' · Выдача' : ' · Продление');
  const name = cell('div', title + ' · ' + item.minutes + ' мин');
  name.append(cell('small', stamp(item.atUtc) + ' · ' + item.tariffName + ' · ' + price(item.hourlyKopecks) + '/ч'));
  li.append(name, cell('strong', price(item.amountKopecks)));
  return li;
}

function fillReport(report) {
  const rows = report.rows;
  const ids = [...new Set(rows.map(row => row.stationId))];
  byId('shift-rows').replaceChildren(...ids.map(id => {
    const group = rows.filter(row => row.stationId === id);
    return line(id, group.find(r => r.action === 'issue'), group.find(r => r.action === 'extend'), subtotal(group));
  }));
  byId('shift-totals').replaceChildren(line('Итого',
    subtotal(rows.filter(r => r.action === 'issue')), subtotal(rows.filter(r => r.action === 'extend')), report));
  byId('shift-detail').hidden = !report.count;
  byId('shift-entries').replaceChildren(...report.entries.map(entry));
}

export function setupShifts(login) {
  const dialog = byId('shift-dialog');
  const launch = byId('open-shift');
  const period = byId('shift-period');
  const message = byId('shift-message');
  const body = byId('shift-body');
  const start = byId('start-shift');
  const end = byId('end-shift');
  const confirm = byId('confirm-shift');
  const dismiss = byId('dismiss-shift');
  const retry = byId('retry-shift');
  let view, online = false, writing = false, reading = false, confirming = false;
  let generation = 0, revision = -1;

  function label(next) {
    if (next == null || next < revision) return;
    revision = next;
    const active = next % 2 === 1;
    launch.classList.toggle('running', active);
    byId('shift-label').textContent = active ? 'Смена №' + (next + 1) / 2 : next ? 'Смена закрыта' : 'Начать смену';
  }

  function controls() {
    launch.disabled = !online;
    dismiss.disabled = writing;
    period.disabled = writing || confirming;
    start.disabled = end.disabled = confirm.disabled = retry.disabled = !online || writing;
    byId('cancel-shift').disabled = writing;
    byId('shift-confirm').hidden = !confirming;
    start.hidden = !view || view.activeNumber != null;
    end.hidden = !view?.activeNumber || view.activeNumber !== view.report?.number;
    byId('shift-actions').hidden = confirming || (start.hidden && end.hidden);
  }

  function render(next) {
    label(next.revision);
    const report = next.report;
    const number = report?.number;
    const unassigned = number === 0;
    const active = report && number === next.activeNumber;
    const status = unassigned ? 'outside' : active ? 'open' : 'closed';
    const options = [];
    if (!next.lastNumber) options.push(new Option('Новая смена', ''));
    for (let i = next.lastNumber; i > 0; i--) {
      options.push(new Option('№' + i + (i === next.activeNumber ? ' · открыта' : ' · закрыта'), i));
    }
    options.push(new Option('Вне смен', '0'));
    period.replaceChildren(...options);
    period.value = number ?? '';
    byId('shift-time').textContent = !report || unassigned ? '' :
      (active ? 'С ' : '') + stamp(report.openedAtUtc) + (active ? '' : ' — ' + stamp(report.closedAtUtc));
    byId('shift-report').hidden = !report;
    byId('shift-intro').hidden = !!report;
    if (report) {
      byId('shift-report').dataset.status = status;
      fillReport(report);
    }
    byId('shift-scope').textContent = unassigned
      ? 'Подтверждённые расчёты до первой смены и между сменами. Операции без цены пропущены.'
      : !report ? 'Прошлые расчёты доступны в разделе «Вне смен».'
      : active ? 'Учитываются выдачи и продления с начала смены. Завершение смены сохранит время гостей.'
      : 'Итог сохранён. Новые операции его не изменят. Время гостей считается отдельно.';
    if (report) byId('shift-scope').textContent += ' Без списаний.';
    body.hidden = false;
    retry.hidden = true;
    message.textContent = '';
    view = next;
  }

  async function load(number = '', command = null) {
    const id = ++generation;
    reading = true;
    writing = !!command;
    controls();
    try {
      const response = command ? await operatorPost(endpoint, command)
        : await fetch(endpoint + (number === '' ? '' : '?number=' + number),
          { cache: 'no-store', signal: AbortSignal.timeout(4500) });
      if (id !== generation) return;
      if (response.status === 401) return login();
      if (response.status === 409) {
        await load();
        if (dialog.open && !body.hidden) message.textContent = 'Данные изменились. Сверьте новый итог перед подтверждением.';
        return;
      }
      if (!response.ok) throw new Error();
      const next = await response.json();
      if (id !== generation) return;
      const before = view?.report;
      if (command || next.revision !== view?.revision || next.report?.number !== before?.number ||
          next.report?.count !== before?.count || body.hidden) render(next);
    } catch {
      if (id !== generation) return;
      message.textContent = command ? 'Результат не получен. Обновите отчёт, чтобы сверить состояние смены.'
        : 'Не удалось получить отчёт. Проверьте связь.';
      body.hidden = true;
      retry.hidden = false;
    } finally {
      if (id === generation) {
        writing = reading = false;
        controls();
      }
    }
  }

  function change(action) {
    // The operator confirms precisely the set of rows they reviewed, including a zero total.
    const request = { operationId: crypto.randomUUID(), action, expectedRevision: view.revision };
    if (action === 'close') request.expectedCount = view.report.count;
    confirming = false;
    load('', request);
  }

  launch.onclick = () => {
    view = null;
    body.hidden = retry.hidden = true;
    message.textContent = 'Загрузка…';
    byId('shift-detail').open = false;
    dialog.showModal();
    load();
  };
  period.onchange = () => {
    byId('shift-detail').open = false;
    body.hidden = true;
    message.textContent = 'Загрузка…';
    load(period.value);
  };
  start.onclick = () => change('open');
  end.onclick = () => {
    // Ignore any background read that started before the close prompt.
    generation++;
    reading = false;
    confirming = true;
    byId('shift-question').textContent = 'Завершить смену №' + view.activeNumber + '?';
    controls();
    byId('cancel-shift').focus();
  };
  confirm.onclick = () => change('close');
  byId('cancel-shift').onclick = () => {
    confirming = false;
    controls();
    end.focus();
    load();
  };
  dismiss.onclick = () => dialog.close();
  dialog.oncancel = event => { if (writing) event.preventDefault(); };
  dialog.onclose = () => {
    generation++;
    reading = writing = confirming = false;
    view = null;
    byId('shift-entries').replaceChildren();
  };
  retry.onclick = () => load();

  return {
    update(available, next) {
      online = available;
      label(next);
      controls();
      if (!online || !dialog.open || reading || confirming || !retry.hidden) return;
      if (next !== view?.revision) load();
      else if (view?.report && !view.report.closedAtUtc) load(period.value);
    }
  };
}
