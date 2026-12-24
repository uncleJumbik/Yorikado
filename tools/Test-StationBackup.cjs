// Node 24, Windows PowerShell. Input: unpacked 0.6.3 and current server EXEs.
// The shared migration fixture owns the synthetic source and a populated control directory.
const { spawnSync } = require('node:child_process');
const { randomUUID } = require('node:crypto');
const { existsSync, mkdtempSync, readdirSync, readFileSync, rmdirSync, unlinkSync } = require('node:fs');
const { tmpdir } = require('node:os');
const { join, resolve } = require('node:path');
const { isDeepStrictEqual } = require('node:util');
const { setupOperator } = require('./OperatorTest.cjs');
const {
  migration, withServer, legacyVisit, signIn, connectStations, unchanged, cleanup,
  check, secret, phase, command, ids, profile, desk, guest
} = require('./StationMigrationKit.cjs');

const equal = (actual, expected) => check(isDeepStrictEqual(actual, expected));
const tariff = '/api/desk/tariff';
const shift = '/api/desk/shift';
const closed = shift + '?number=1';
const operations = id => desk(id) + '/operations';
const commands = id => desk(id) + '/commands';

async function workspace(run) {
  const root = mkdtempSync(join(tmpdir(), 'yorikado backup '));
  const file = join(root, 'fixture.ybak');
  const restored = join(root, 'restored');
  try {
    await run({ root, file, restored });
  } finally {
    if (existsSync(restored)) cleanup(restored);
    for (const path of [file, file + '.tmp']) if (existsSync(path)) unlinkSync(path);
    rmdirSync(root);
  }
}

// No terminal inheritance, shell interpolation or diagnostic output containing paths or secrets.
function cli(exe, args, cwd, success = true) {
  const result = spawnSync(exe, args, { cwd, windowsHide: true, timeout: 20000, encoding: 'utf8' });
  check(!result.error && result.status !== null && (result.status === 0) === success);
  check(!result.stdout.includes('YORIKADO_URL='));
}

function inspectZip(root) {
  // Read through the platform ZIP library independently of the server verifier.
  const script = String.raw`
    $ErrorActionPreference = 'Stop'
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead((Join-Path $PWD 'fixture.ybak'))
    try {
      $expected = 'manifest.json','station-07.json','station-08.json','tariff.json','shifts.json'
      if ($archive.Entries.Count -ne $expected.Count) { throw 'Entry count' }
      foreach ($name in $expected) {
        $entry = $archive.GetEntry($name)
        if (!$entry -or !$entry.Length) { throw 'Missing entry' }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $json = $reader.ReadToEnd() }
        finally { $reader.Dispose() }
        if ($json -match '"(secret|passwordHash|password|accessToken|refreshToken)"\s*:') { throw 'Private field' }
      }
    }
    finally { $archive.Dispose() }
  `;
  cli('powershell.exe', ['-NoProfile', '-NonInteractive', '-Command', script], root);
}

async function seed(call, operator, source) {
  phase('paired 0.6.3 source and two shifts');
  const stations = await connectStations(call, source);
  const shifts = [
    { operationId: secret(randomUUID()), action: 'open', expectedRevision: 0 },
    { operationId: secret(randomUUID()), action: 'close', expectedRevision: 1, expectedCount: 4 },
    { operationId: secret(randomUUID()), action: 'open', expectedRevision: 2 }
  ];
  await call(shift, operator, shifts[0]);
  const visits = {};
  for (const id of ids) {
    visits[id] = await legacyVisit(call, operator, id, id === '07' ? 60 : 120, stations[id]);
  }
  await call(shift, operator, shifts[1]);
  const rate = await call(tariff, operator, { expectedRevision: 1, hourlyKopecks: 24150 });
  check(rate.revision === 2 && rate.hourlyKopecks === 24150);
  await call(shift, operator, shifts[2]);
  for (const id of ids) {
    const visit = visits[id];
    visit.extra = command(visit.state, 'extend', { minutes: 30, tariffRevision: 2 });
    const result = await call(commands(id), operator, visit.extra);
    check(result.replayed === false && result.state.status === 'active');
    check(Date.parse(result.state.endsAtUtc) - Date.parse(visit.state.endsAtUtc) === 1800000);
    visit.state = result.state;
    secret(visit.state.endsAtUtc);
    visit.history = await call(operations(id), operator);
    check(visit.history.length === 3 && visit.history[0].amountKopecks === 12075);
  }
  const first = await call(closed, operator);
  const active = await call(shift, operator);
  check(first.report.closedAtUtc && first.report.count === 4 && first.report.amountKopecks === 72000);
  check(active.activeNumber === 2 && active.report.count === 2 && active.report.amountKopecks === 24150);

  phase('live backup refused');
  await workspace(async ({ root, file }) => {
    cli(resolve(process.argv[3]), ['--backup', file, '--data-dir', source], root, false);
    check(readdirSync(root).length === 0);
  });
  equal(await call(shift, operator), active);
  console.log('PASS backup refused while 0.6.3 was running, no archive created, original server still responding');
  return { source, stations, visits, rate, shifts, first, active };
}

async function recovered(call, dir, saved, oldPassword, password) {
  await call(shift, saved.operator, undefined, 401);
  const anonymous = { cookies: new Map() };
  anonymous.csrf = secret((await call('/api/auth/token', anonymous)).token);
  await call('/api/auth/login', anonymous, { password: oldPassword }, 401);
  const operator = await signIn(call, password);
  for (const id of ids) {
    const old = JSON.parse(readFileSync(join(saved.source, profile(id)), 'utf8'));
    const fresh = JSON.parse(readFileSync(join(dir, profile(id)), 'utf8'));
    check(fresh.stationId === id && fresh.secret !== old.secret);
    await call(guest(id), saved.stations[id], undefined, 401);
    await call(guest(id) + '/connect', {}, { secret: old.secret }, 401);
  }
  const stations = await connectStations(call, dir);
  const unchangedStore = async () => {
    equal(await call(tariff, operator), saved.rate);
    equal(await call(closed, operator), saved.first);
    equal(await call(shift, operator), saved.active);
    for (const id of ids) {
      const expected = saved.visits[id];
      unchanged(await call(desk(id), operator), expected.state);
      equal(await call(operations(id), operator), expected.history);
      const view = await call(guest(id), stations[id]);
      check(view.stationId === id && view.status === 'active' && view.sessionId === expected.state.sessionId);
      check(view.endsAtUtc === expected.state.endsAtUtc && view.remainingSeconds > 0);
    }
  };
  await unchangedStore();
  for (const input of saved.shifts) equal(await call(shift, operator, input), saved.active);
  for (const id of ids) {
    const visit = saved.visits[id];
    for (const input of [visit.issue, visit.extension, visit.extra]) {
      const result = await call(commands(id), operator, input);
      check(result.replayed === true);
      unchanged(result.state, visit.state);
    }
  }
  await unchangedStore();
}

async function verify({ newExe, copy, password, saved, assertOriginal }) {
  await workspace(async ({ root, file, restored }) => {
    phase('offline backup, ZIP contents and CLI verification');
    const backup = ['--backup', file, '--data-dir', saved.source];
    cli(newExe, backup, root);
    const archive = readFileSync(file);
    inspectZip(root);
    cli(newExe, ['--verify-backup', file], root);
    cli(newExe, backup, root, false);
    check(readFileSync(file).equals(archive));
    assertOriginal(saved.source);
    console.log('PASS offline ZIP verified, only manifest, two station files, tariff and shifts, overwrite refused');

    phase('populated target rejected');
    const inventory = readdirSync(copy, { recursive: true }).sort();
    cli(newExe, ['--restore', file, '--data-dir', copy], root, false);
    equal(readdirSync(copy, { recursive: true }).sort(), inventory);
    assertOriginal(copy);
    console.log('PASS restore refused populated target without changing its files');

    phase('fresh restore requires operator setup');
    check(!existsSync(restored));
    cli(newExe, ['--restore', file, '--data-dir', restored], root);
    for (const name of ['station-07.json', 'station-08.json', 'tariff.json', 'shifts.json']) {
      check(readFileSync(join(restored, name)).equals(readFileSync(join(saved.source, name))));
    }
    console.log('PASS restored station histories, tariff and shifts byte-identical to stopped 0.6.3 data');
    check(existsSync(join(restored, 'stations.json')) && !existsSync(join(restored, 'operator.json')));
    for (const id of ids) check(existsSync(join(restored, profile(id))));
    cli(newExe, ['--data-dir', restored, '--port', '0'], root, false);
    check(!existsSync(join(restored, 'operator.json')));
    const newPassword = secret(await setupOperator(newExe, restored));
    check(newPassword !== password);

    phase('new credentials and restored state');
    const test = call => recovered(call, restored, saved, password, newPassword);
    await withServer(newExe, restored, test);
    console.log('PASS no inherited operator, startup blocked until setup, old credentials and both prior profiles rejected');
    phase('restarted restored server and receipt replay');
    await withServer(newExe, restored, test);
    assertOriginal(saved.source);
    check(readFileSync(file).equals(archive));
    console.log('PASS restart preserved both deadlines, fractional tariff, six operations, closed shift (72000 kopecks), open shift (24150 kopecks), all retries idempotent');
  });
}

migration({ paired: true, seed, verify });
