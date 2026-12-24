// Node 24. Arguments: unpacked 0.6.2 and current server EXEs, in that order.
const { randomUUID } = require('node:crypto');
const { isDeepStrictEqual } = require('node:util');
const {
  migration, withServer, legacyVisit, signIn, connectStations, unchanged,
  check, secret, phase, command, ids, desk, guest
} = require('./StationMigrationKit.cjs');

const shift = '/api/desk/shift';
const report = number => shift + '?number=' + number;
const tariff = '/api/desk/tariff';
const commands = id => desk(id) + '/commands';
const open = expectedRevision => ({ operationId: secret(randomUUID()), action: 'open', expectedRevision });
const close = (expectedRevision, expectedCount) =>
  ({ operationId: secret(randomUUID()), action: 'close', expectedRevision, expectedCount });
const equal = (actual, expected) => check(isDeepStrictEqual(actual, expected));

// Each expected row is [confirmations, minutes, kopecks]. Require zero rows too.
const historical = {
  '07.issue': [1, 60, 18000], '07.extend': [1, 30, 9000],
  '08.issue': [1, 120, 36000], '08.extend': [1, 30, 9000]
};
const first = {
  '07.extend': [2, 60, 22125], '08.issue': [1, 60, 20100], '08.extend': [1, 30, 10050]
};
const between = { ...historical, '07.extend': [2, 90, 29100] };
const second = { '08.extend': [1, 30, 10050] };

function checkReport(value, number, expected) {
  check(value.number === number && value.rows.length === ids.length * 2);
  const totals = [0, 0, 0];
  for (const id of ids) {
    for (const action of ['issue', 'extend']) {
      const row = value.rows.find(r => r.stationId === id && r.action === action);
      const amounts = expected[id + '.' + action] ?? [0, 0, 0];
      equal([row.count, row.minutes, row.amountKopecks], amounts);
      amounts.forEach((amount, i) => totals[i] += amount);
    }
  }
  equal([value.count, value.minutes, value.amountKopecks], totals);
}

function checkLatest(view, revision, expected) {
  const number = Math.ceil(revision / 2);
  const active = revision % 2 === 1;
  check(view.revision === revision && view.lastNumber === number);
  check(view.activeNumber === (active ? number : null));
  if (!number) return check(view.report === null);
  const { openedAtUtc, closedAtUtc } = view.report;
  check(Number.isFinite(Date.parse(openedAtUtc)));
  check(active ? closedAtUtc === null : Date.parse(closedAtUtc) >= Date.parse(openedAtUtc));
  checkReport(view.report, number, expected);
}

async function seed(call, operator, source) {
  phase('0.6.2 paired visits and historical calculations');
  const stations = await connectStations(call, source);
  const visits = {};
  for (const id of ids) {
    visits[id] = await legacyVisit(call, operator, id, id === '07' ? 60 : 120, stations[id]);
    const entries = await call(desk(id) + '/operations', operator);
    check(entries.length === 2);
    for (const entry of entries) {
      equal([1, entry.minutes, entry.amountKopecks], historical[id + '.' + entry.action]);
    }
  }
  // Old confirmations must survive a different rate at migration time.
  const rate = await call(tariff, operator, { expectedRevision: 1, hourlyKopecks: 24150 });
  check(rate.revision === 2 && rate.hourlyKopecks === 24150);
  return { visits };
}

async function verify({ newExe, copy, password, saved }) {
  const start = scenario => withServer(newExe, copy, async call => {
    const operator = await signIn(call, password);
    const stations = await connectStations(call, copy);
    const read = number => call(number === undefined ? shift : report(number), operator);
    const post = (body, status) => call(shift, operator, body, status);
    const apply = (id, body, status) => call(commands(id), operator, body, status);
    const state = id => call(desk(id), operator);
    const priced = async (id, action, minutes, tariffRevision) => {
      const input = command(await state(id), action, { minutes, tariffRevision });
      const reply = await apply(id, input);
      check(reply.replayed === false);
      if (action === 'issue') {
        secret(reply.state.sessionId);
        secret(reply.state.code);
      }
      const retry = await apply(id, input);
      check(retry.replayed === true);
      unchanged(retry.state, reply.state);
      return input;
    };
    return scenario({ call, operator, stations, read, post, apply, state, priced });
  });

  const openFirst = open(0);
  const closeFirst = close(1, 4);
  phase('0.6.2 copy, operator access and CSRF');
  const beforeRestart = await start(async ({ call, operator, stations, read, post, apply, state, priced }) => {
    const initial = await read();
    checkLatest(initial, 0);
    checkReport((await read(0)).report, 0, historical);
    for (const id of ids) {
      const current = await state(id);
      unchanged(current, saved.visits[id].state);
      check(current.tariff.revision === 2 && current.tariff.hourlyKopecks === 24150);
      const view = await call(guest(id), stations[id]);
      check(view.sessionId === current.sessionId && !('shift' in view) && !('report' in view));
    }
    for (const principal of [{}, ...Object.values(stations)]) {
      await call(shift, principal, undefined, 401);
      await call(report(0), principal, undefined, 401);
      await call(shift, principal, openFirst, 401);
    }
    await call(shift, { cookies: operator.cookies }, openFirst, 403);
    await call(shift, { ...operator, csrf: 'invalid' }, openFirst, 403);
    equal(await read(), initial);
    console.log('PASS 0.6.2 visits and rate preserved, four unassigned confirmations total 72000 kopecks, role and CSRF checks');

    phase('open, duplicate, stale revision and changed command ID payload');
    const opened = await post(openFirst);
    checkLatest(opened, 1, {});
    equal(await post(openFirst), opened);
    await post(close(0, 0), 409);
    await post({ ...close(1, 0), operationId: openFirst.operationId }, 409);
    for (const id of ids) {
      for (const input of [saved.visits[id].issue, saved.visits[id].extension]) {
        check((await apply(id, input)).replayed === true);
      }
    }
    equal(await read(), opened);
    checkReport((await read(0)).report, 0, historical);

    phase('priced confirmations and stale close count');
    const extended = await priced('07', 'extend', 30, 2);
    const preview = await read();
    checkLatest(preview, 1, { '07.extend': [1, 30, 12075] });
    const outdated = close(1, preview.report.count);
    await call(tariff, operator, { expectedRevision: 2, hourlyKopecks: 20100 });
    await apply('07', command(await state('07'), 'extend', { minutes: 30, tariffRevision: 2 }), 409);
    equal(await read(), preview);
    await priced('07', 'extend', 30, 3);
    await apply('08', command(await state('08'), 'end'));
    await priced('08', 'issue', 60, 3);
    const ticket = await state('08');
    const redeem = command(ticket, 'redeem', { code: ticket.code });
    await call(guest('08') + '/commands', stations['08'], redeem);
    await priced('08', 'extend', 30, 3);
    const running = await read();
    checkLatest(running, 1, first);
    check(running.report.openedAtUtc === opened.report.openedAtUtc);
    await post(outdated, 409);
    await post(close(1), 400);
    await call(shift, stations['08'], closeFirst, 401);
    await call(shift, { cookies: operator.cookies }, closeFirst, 403);
    equal(await read(), running);
    console.log('PASS open retried once, stale revision, changed payload, stale or absent count rejected, four entries at two rates');
    return { running, extended, operator };
  });

  phase('restart during first shift and close');
  const closed = await start(async ({ call, read, post, apply, state }) => {
    await call(shift, beforeRestart.operator, undefined, 401);
    equal(await read(), beforeRestart.running);
    equal(await post(openFirst), beforeRestart.running);
    check((await apply('07', beforeRestart.extended)).replayed === true);
    equal(await read(), beforeRestart.running);
    const active = await Promise.all(ids.map(state));
    const result = await post(closeFirst);
    checkLatest(result, 2, first);
    check(result.report.openedAtUtc === beforeRestart.running.report.openedAtUtc);
    equal(await post(closeFirst), result);
    await post({ ...open(2), operationId: closeFirst.operationId }, 409);
    equal(await read(), result);
    for (const visit of active) unchanged(await state(visit.stationId), visit);
    console.log('PASS restart preserved active shift, close kept four confirmations at 52275 kopecks, duplicate close unchanged');
    return result;
  });

  phase('restart after closure, gap and second shift');
  const latest = await start(async ({ read, post, priced, apply }) => {
    equal(await read(), closed);
    equal(await post(closeFirst), closed);
    await priced('07', 'extend', 60, 3);
    checkReport((await read(0)).report, 0, between);
    equal(await read(), closed);
    const opened = await post(open(2));
    checkLatest(opened, 3, {});
    equal(await post(openFirst), opened);
    equal(await post(closeFirst), opened);
    check((await apply('07', beforeRestart.extended)).replayed === true);
    equal(await read(), opened);
    await priced('08', 'extend', 30, 3);
    checkLatest(await read(), 3, second);
    const final = await post(close(3, 1));
    checkLatest(final, 4, second);
    equal((await read(1)).report, closed.report);
    return final;
  });

  phase('restart after both shifts');
  await start(async ({ read, post }) => {
    equal(await read(), latest);
    equal(await post(openFirst), latest);
    equal(await post(closeFirst), latest);
    equal((await read(1)).report, closed.report);
    equal((await read(2)).report, latest.report);
    checkReport((await read(0)).report, 0, between);
    console.log('PASS old retries return latest view, closed summary immutable, unassigned and second shift totals separate after restart');
  });
}

migration({ paired: true, seed, verify });
