// Node 24. Arguments: unpacked 0.6.1 and current server EXEs, in that order.
const { isDeepStrictEqual } = require('node:util');
const {
  migration, withServer, legacyVisit, signIn, connectStations, unchanged,
  check, secret, phase, command, ids, desk, guest
} = require('./StationMigrationKit.cjs');

const tariff = '/api/desk/tariff';
const operations = id => desk(id) + '/operations';
const commands = id => desk(id) + '/commands';
const original = { revision: 1, hourlyKopecks: 18000 };
const updated = { revision: 2, hourlyKopecks: 24150 };
const change = { expectedRevision: original.revision, hourlyKopecks: updated.hourlyKopecks };

async function seed(call, operator, source) {
  const stations = await connectStations(call, source);
  const visits = {};
  for (const id of ids) {
    visits[id] = await legacyVisit(call, operator, id, id === '07' ? 60 : 120, stations[id]);
    check(!('tariff' in visits[id].state));
  }
  check(visits['07'].state.sessionId !== visits['08'].state.sessionId);
  for (const id of ids) unchanged(await call(desk(id), operator), visits[id].state);
  return { visits, stations };
}

function checkTariff(value, expected) {
  check(value.name === 'Тестовый' && value.revision === expected.revision);
  check(value.hourlyKopecks === expected.hourlyKopecks);
  for (const minutes of [30, 60, 120, 180]) {
    const matches = value.quotes.filter(quote => quote.minutes === minutes);
    check(matches.length === 1 && matches[0].amountKopecks === minutes * expected.hourlyKopecks / 60);
  }
}

function checkGuest(view, state) {
  check(view.stationId === state.stationId && view.sessionId === state.sessionId);
  check(view.status === state.status && view.revision === state.revision && view.endsAtUtc === state.endsAtUtc);
  check(!view.code && !view.events.length);
  for (const key of ['tariff', 'operations', 'quotes', 'tariffRevision', 'tariffName', 'hourlyKopecks', 'amountKopecks'])
    check(!(key in view));
}

async function access(call, copy, password, previous) {
  await call(tariff, previous.operator, undefined, 401);
  for (const id of ids) await call(guest(id), previous.stations[id], undefined, 401);
  return { operator: await signIn(call, password), stations: await connectStations(call, copy) };
}

async function denied(call, { operator, stations }, states) {
  for (const principal of [{}, ...Object.values(stations)]) {
    await call(tariff, principal, undefined, 401);
    await call(tariff, principal, change, 401);
    for (const id of ids) await call(operations(id), principal, undefined, 401);
  }
  const missingCsrf = { cookies: operator.cookies };
  await call(tariff, missingCsrf, change, 403);
  const extend = command(states['07'], 'extend', { minutes: 30, tariffRevision: 1 });
  await call(commands('07'), missingCsrf, extend, 403);
  console.log('PASS tariffs and confirmations denied to guests and anonymous requests, edits require operator CSRF');
}

async function verify({ newExe, copy, password, saved }) {
  const states = { '07': saved.visits['07'].state, '08': saved.visits['08'].state };
  const history = { '07': [], '08': [] };
  const receipts = ids.map(id => [id, saved.visits[id].issue]);
  for (const id of ids) receipts.push([id, saved.visits[id].extension]);

  async function checkBoth(call, { operator, stations }, expected) {
    checkTariff(await call(tariff, operator), expected);
    for (const id of ids) {
      const current = await call(desk(id), operator);
      unchanged(current, states[id]);
      checkTariff(current.tariff, expected);
      checkGuest(await call(guest(id), stations[id]), current);
      check(isDeepStrictEqual(await call(operations(id), operator), history[id]));
    }
  }

  async function replay(call, actors, expected) {
    for (const [id, input] of receipts) {
      const reply = await call(commands(id), actors.operator, input);
      check(reply.replayed === true);
      unchanged(reply.state, states[id]);
    }
    await checkBoth(call, actors, expected);
  }

  async function confirm(call, actors, id, action, minutes, rate, amountKopecks) {
    const before = states[id];
    const input = command(before, action, { minutes, tariffRevision: rate.revision });
    const result = await call(commands(id), actors.operator, input);
    const next = result.state;
    check(result.replayed === false && next.revision === before.revision + 1);
    if (action === 'extend') {
      check(next.status === 'active' && next.sessionId === before.sessionId);
      check(next.minutes === before.minutes + minutes && next.startedAtUtc === before.startedAtUtc);
      check(Date.parse(next.endsAtUtc) - Date.parse(before.endsAtUtc) === minutes * 60000);
      secret(next.endsAtUtc);
    } else {
      check(next.status === 'issued' && next.minutes === minutes && /^\d{6}$/.test(next.code));
      secret(next.code);
      secret(next.sessionId);
    }
    const [entry] = await call(operations(id), actors.operator);
    check(Number.isFinite(Date.parse(entry.atUtc)));
    if (history[id].length) check(Date.parse(entry.atUtc) >= Date.parse(history[id][0].atUtc));
    history[id].unshift({
      stationId: id, action, minutes, tariffName: 'Тестовый', amountKopecks,
      hourlyKopecks: rate.hourlyKopecks, atUtc: entry.atUtc, tariffRevision: rate.revision
    });
    states[id] = next;
    receipts.push([id, input]);
    await checkBoth(call, actors, rate);
  }

  phase('copy of 0.6.1 dual station data');
  const previous = await withServer(newExe, copy, async call => {
    const actors = await access(call, copy, password, saved);
    const { operator } = actors;
    await checkBoth(call, actors, original);
    await replay(call, actors, original);
    console.log('PASS 0.6.1 operator and both profiles, clocks and old issue/extend receipts intact, no invented amounts');

    phase('operator-only prices and confirmations');
    await denied(call, actors, states);
    await checkBoth(call, actors, original);
    phase('first priced 07 extension');
    await confirm(call, actors, '07', 'extend', 30, original, 9000);

    phase('tariff change and stale requests');
    const beforeChange = command(states['07'], 'extend', { minutes: 30, tariffRevision: 1 });
    checkTariff(await call(tariff, operator, change), updated);
    await call(tariff, operator, { ...change, hourlyKopecks: 28000 }, 409);
    await call(commands('07'), operator, beforeChange, 409);
    await call(commands('07'), operator, command(states['07'], 'extend', { minutes: 30 }), 409);
    await checkBoth(call, actors, updated);
    await replay(call, actors, updated);
    console.log('PASS stale tariff update and stale or missing command revisions rejected, first price preserved on retry');

    phase('second priced 07 extension and isolated history');
    await confirm(call, actors, '07', 'extend', 30, updated, 12075);
    await replay(call, actors, updated);
    console.log('PASS two 07 confirmations newest first, exact 12075 and 9000 kopecks, 08 unchanged');
    return actors;
  });

  phase('restart with both visits and historical prices');
  await withServer(newExe, copy, async call => {
    const actors = await access(call, copy, password, previous);
    await checkBoth(call, actors, updated);
    await replay(call, actors, updated);
    console.log('PASS restart preserved both clocks, tariff, old and new receipts, no duplicate confirmations');

    phase('new 08 issue after restart');
    const close = command(states['08'], 'end');
    const ended = await call(commands('08'), actors.operator, close);
    check(ended.state.status === 'free' && !ended.replayed);
    states['08'] = ended.state;
    await checkBoth(call, actors, updated);
    await call(commands('08'), actors.operator, command(states['08'], 'issue', { minutes: 60, tariffRevision: 1 }), 409);
    await confirm(call, actors, '08', 'issue', 60, updated, 24150);
    await replay(call, actors, updated);
    console.log('PASS new 08 issue at 24150 kopecks once, stale issue rejected, 07 history unaffected');
  });
}

migration({ paired: true, seed, verify });
