// Node 24. Arguments: the unpacked 0.6.0 server EXE and the new server EXE.
const { readFileSync, existsSync } = require('node:fs');
const { join } = require('node:path');
const {
  migration, withServer, setupStations, legacyVisit, signIn, connectStations, unchanged,
  check, secret, phase, command, ids, profile, desk, guest
} = require('./StationMigrationKit.cjs');

async function verifyPair(call, dir, password, saved) {
  phase('migrated operator and 07 receipt');
  await call(desk('07'), saved.operator, undefined, 401);
  const operator = await signIn(call, password);
  const read = id => call(desk(id), operator);
  const apply = (id, body) => call(desk(id) + '/commands', operator, body);
  const replay07 = async () => {
    const reply = await apply('07', saved.extension);
    check(reply.replayed === true);
    unchanged(reply.state, saved.state);
    unchanged(await read('07'), saved.state);
  };
  unchanged(await read('07'), saved.state);
  await replay07();
  const free = await read('08');
  check(free.stationId === '08' && free.status === 'free' && !free.sessionId && !free.events.length);
  console.log('PASS 0.6.0 login, 07 visit, history, deadline and extension receipt preserved, 08 free');

  phase('station binding');
  const station = await connectStations(call, dir, true);
  for (const id of ids) {
    const other = id === '07' ? '08' : '07';
    const view = await call(guest(id), station[id]);
    check(view.stationId === id && !view.code && !view.events.length);
    await call(desk(id), station[id], undefined, 401);
    await call(guest(other), station[id], undefined, 403);
  }
  await call(guest('09'), station['07'], undefined, 404);
  await call(desk('09'), operator, undefined, 404);
  console.log('PASS separate station profiles, foreign profile rejected, token scoped to one station, 09 absent');

  phase('station role denied operator actions');
  // Reuse the old operation ID on another station. Both receipts must remain independent.
  const issue08 = command(free, 'issue', { minutes: 120, operationId: saved.extension.operationId });
  for (const [id, input] of [['08', issue08], ['07', command(saved.state, 'end')],
    ['07', command(saved.state, 'extend', { minutes: 30 })]]) {
    await call(guest(id) + '/commands', station[id], input, 400);
    await call(desk(id) + '/commands', station[id], input, 401);
  }
  unchanged(await read('07'), saved.state);
  unchanged(await read('08'), free);

  phase('valid 08 ticket with wrong authority');
  const reply = await apply('08', issue08);
  const ticket = reply.state;
  check(reply.replayed === false && ticket.status === 'issued' && ticket.stationId === '08');
  check(ticket.minutes === 120 && ticket.sessionId !== saved.state.sessionId && /^\d{6}$/.test(ticket.code));
  secret(ticket.sessionId);
  const view = await call(guest('08'), station['08']);
  check(view.stationId === '08' && view.sessionId === ticket.sessionId && !view.code && !view.events.length);
  const redeem = command(view, 'redeem', { code: secret(ticket.code) });
  for (const [credentials, status] of [[{}, 401], [operator, 401], [station['07'], 403]]) {
    await call(guest('08'), credentials, undefined, status);
    await call(guest('08') + '/commands', credentials, redeem, status);
    unchanged(await read('08'), ticket);
  }
  const accepted = await call(guest('08') + '/commands', station['08'], redeem);
  check(accepted.replayed === false && accepted.state.status === 'active');
  check(accepted.state.stationId === '08' && accepted.state.sessionId === ticket.sessionId);
  check(accepted.state.minutes === 120 && !accepted.state.code && !accepted.state.events.length);
  console.log('PASS desk actions denied to stations, valid 08 redemption denied to anonymous, desk and 07, accepted for 08');

  phase('station-local command receipts');
  const visit08 = await read('08');
  const retry = await apply('08', issue08);
  check(retry.replayed === true);
  unchanged(retry.state, visit08);
  await replay07();
  unchanged(await read('08'), visit08);
  console.log('PASS identical operation ID on 07 and 08, separate successful retries, neither clock extended twice');
}

async function verify({ newExe, copy, password, saved, assertOriginal }) {
  phase('single-station compatibility and running server lock');
  await withServer(newExe, copy, async call => {
    const view = await call(guest('07'));
    check(view.sessionId === saved.state.sessionId && view.endsAtUtc === saved.state.endsAtUtc);
    setupStations(newExe, copy, false);
    check(!existsSync(join(copy, 'stations.json')) && !existsSync(join(copy, 'profiles')));
    check((await call(guest('07'))).sessionId === saved.state.sessionId);
  });
  console.log('PASS original 07 single mode on the copy, enrollment refused while server was running');

  phase('offline enrollment and repeat refusal');
  setupStations(newExe, copy, true);
  const files = ['stations.json', profile('07'), profile('08')];
  const enrolled = files.map(name => readFileSync(join(copy, name)));
  setupStations(newExe, copy, false);
  files.forEach((name, i) => check(readFileSync(join(copy, name)).equals(enrolled[i])));
  assertOriginal(copy);
  console.log('PASS offline enrollment preserved copied files, repeat refused without rotating either profile');

  await withServer(newExe, copy, call => verifyPair(call, copy, password, saved));
}

migration({ seed: (call, operator) => legacyVisit(call, operator, '07', 60), verify });
