import { operatorPost } from './auth.js';

const byId = id => document.getElementById(id);
const whole = new Intl.NumberFormat('ru-RU');
const fractional = new Intl.NumberFormat('ru-RU', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
const when = new Intl.DateTimeFormat('ru-RU', { dateStyle: 'short', timeStyle: 'medium' });
export const price = value => (value % 100 ? fractional : whole).format(value / 100) + ' ₽';

function parseKopecks(text) {
  const match = /^([0-9]{1,6})(?:[,.]([0-9]{1,2}))?$/.exec(text.trim());
  return match ? Number(match[1]) * 100 + Number((match[2] || '').padEnd(2, '0')) : 0;
}

export function setupPricing(api, login, onRate) {
  const editor = byId('tariff-dialog');
  const history = byId('operations-dialog');
  const input = byId('hourly-price');
  const error = byId('rate-error');
  const list = byId('operations-list');
  const status = byId('operations-status');
  const save = byId('save-tariff');
  const duration = byId('duration').elements.minutes;
  let tariff, editing, saving = false, available = false, request = 0;

  // Display the server quote, never compute an amount to submit in the browser.
  function showQuote() {
    const quote = tariff.quotes.find(item => item.minutes === Number(duration.value));
    if (!quote) throw new Error();
    byId('quote').dataset.kopecks = quote.amountKopecks;
    byId('quote-duration').textContent = 'Расчёт за ' + quote.minutes + ' мин';
    byId('quote-amount').textContent = price(quote.amountKopecks);
  }
  byId('choices').addEventListener('change', showQuote);

  function controls() {
    byId('edit-tariff').disabled = !available || saving;
    byId('open-operations').disabled = !available;
    byId('cancel-tariff').disabled = input.disabled = saving;
    save.disabled = !available || saving || editing !== tariff?.revision;
  }

  const stations = Array.from(byId('station-select').options, option => option.value);
  const names = new Intl.ListFormat('ru-RU').format(stations);
  byId('tariff-scope').textContent = stations.length > 1 ? 'Одна цена для станций ' + names + '.' : 'Станция ' + names;
  byId('edit-tariff').onclick = () => {
    editing = tariff.revision;
    error.textContent = '';
    input.value = (tariff.hourlyKopecks / 100).toFixed(2).replace('.', ',');
    controls();
    editor.showModal();
    input.select();
  };
  editor.oncancel = event => { if (saving) event.preventDefault(); };
  byId('cancel-tariff').onclick = () => editor.close();
  byId('tariff-form').onsubmit = async event => {
    event.preventDefault();
    if (save.disabled) return;
    const hourlyKopecks = parseKopecks(input.value);
    if (!hourlyKopecks) {
      error.textContent = 'Введите цену от 0,01 до 999 999,99 ₽ с точностью до копейки.';
      input.focus();
      return;
    }
    saving = true;
    controls();
    try {
      const result = await operatorPost('/api/desk/tariff', { expectedRevision: editing, hourlyKopecks });
      if (result.status === 401) return login();
      if (result.status === 409) {
        onRate((await result.json()).tariff);
        return;
      }
      if (!result.ok) throw new Error();
      const next = await result.json();
      editor.close();
      onRate(next);
    } catch {
      error.textContent = 'Изменение не подтверждено. Проверьте текущую цену перед повтором.';
    } finally {
      saving = false;
      controls();
    }
  };

  function operation(entry) {
    const row = document.createElement('li');
    row.dataset.kopecks = entry.amountKopecks;
    const detail = document.createElement('div');
    detail.textContent = (entry.action === 'issue' ? 'Выдача' : 'Продление') + ' · ' + entry.minutes + ' мин';
    const meta = document.createElement('small');
    meta.textContent = entry.tariffName + ' · ' + price(entry.hourlyKopecks) + '/ч';
    const time = document.createElement('small');
    time.textContent = when.format(new Date(entry.atUtc));
    detail.append(meta, time);
    const amount = document.createElement('strong');
    amount.textContent = price(entry.amountKopecks);
    row.append(detail, amount);
    return row;
  }

  async function loadOperations() {
    const token = ++request;
    list.replaceChildren();
    status.textContent = 'Загрузка…';
    try {
      const response = await fetch(api + '/operations', { cache: 'no-store', signal: AbortSignal.timeout(5000) });
      if (response.status === 401) return login();
      if (!response.ok) throw new Error();
      const entries = await response.json();
      if (request !== token || !history.open) return;
      list.replaceChildren(...entries.map(operation));
      status.textContent = entries.length ? '' : 'Подтверждённых операций пока нет.';
    } catch {
      if (request === token) status.textContent = 'Не удалось получить операции. Откройте список ещё раз.';
    }
  }
  byId('close-operations').onclick = () => history.close();
  history.onclose = () => { request++; list.replaceChildren(); };
  byId('open-operations').onclick = () => { history.showModal(); loadOperations(); };

  return {
    enable(value) {
      available = value;
      controls();
    },
    render(next, stationChanged = false) {
      tariff = next;
      byId('rate-label').textContent = tariff.name + ' · ' + price(tariff.hourlyKopecks) + '/ч';
      if (editor.open && editing !== tariff.revision) {
        error.textContent = 'Ставка изменилась. Откройте тариф заново, чтобы увидеть новую цену.';
      }
      showQuote();
      controls();
      if (history.open && stationChanged) loadOperations();
    },
    get revision() { return tariff?.revision; }
  };
}
