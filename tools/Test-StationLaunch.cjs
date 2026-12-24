// Usage: node tools/Test-StationLaunch.cjs <unpacked kit> <trusted Yorikado.LaunchStub.exe>
// Run on one interactive Windows desktop. Never add mappings to the supplied package.
const { basename, dirname, join, resolve } = require('node:path');
const { tmpdir } = require('node:os');
const { setTimeout: delay } = require('node:timers/promises');
const {
  constants, copyFileSync, existsSync, lstatSync, mkdirSync, mkdtempSync, readdirSync,
  readFileSync, rmdirSync, unlinkSync, writeFileSync
} = require('node:fs');
const { runStationTest, check } = require('./StationTestKit.cjs');

const stubName = 'Yorikado.LaunchStub';
const ids = ['07', '08'];

// Only copy runtime files, bundled assets and web resources. Skip local configuration,
// data, overrides and links. Keep a manifest for exact cleanup, including partial setup.
function prepare(root, files, folders) {
  check(process.argv.length === 4);
  const source = resolve(process.argv[2]);
  const stub = resolve(process.argv[3]);
  check([source, stub, root].every(path => /^[a-z]:\\/i.test(path)));
  check(basename(stub) === stubName + '.exe' && lstatSync(source).isDirectory());

  function directory(path) {
    mkdirSync(path);
    folders.push(path);
    return path;
  }

  function copy(from, to) {
    check(lstatSync(from).isFile());
    copyFileSync(from, to, constants.COPYFILE_EXCL);
    files.push(to);
  }

  function mirror(from, to, bundled = false) {
    check(lstatSync(from).isDirectory());
    directory(to);
    for (const item of readdirSync(from, { withFileTypes: true })) {
      const name = item.name;
      if (/^(overrides|profiles|private|data)$/i.test(name)) continue;
      const src = join(from, name), dst = join(to, name);
      if (item.isDirectory()) {
        const assets = /^(Assets|wwwroot)$/i.test(name);
        if (bundled || assets || /^[a-z]{2,3}(-[a-z]{2,4})?$/i.test(name)) mirror(src, dst, bundled || assets);
      } else if (item.isFile()) {
        const runtime = /\.dll$/i.test(name) ||
          /^Yorikado(\.Server)?\.(exe|deps\.json|runtimeconfig\.json|staticwebassets\.endpoints\.json)$/i.test(name);
        const asset = bundled && (/\.(js|html|css|svg|png|ico|ttf)$/i.test(name) ||
          /^(catalog|(ru|en)\.(commerce|login|settings|shell))\.json$/i.test(name));
        if (runtime || asset) copy(src, dst);
      }
    }
  }

  for (const part of ['Client', 'Server']) mirror(join(source, part), join(root, part));
  const overrides = directory(join(root, 'Client', 'overrides'));
  const markers = {};
  for (const id of [...ids, 'local']) {
    const folder = directory(join(root, 'Launch probe ' + id));
    for (const suffix of ['.exe', '.dll', '.deps.json', '.runtimeconfig.json']) {
      const name = stubName + suffix;
      copy(join(dirname(stub), name), join(folder, name));
    }
    const exe = join(folder, basename(stub));
    markers[id] = join(folder, 'launches.txt');
    files.push(markers[id]); // Only the test stub creates its own marker.
    const local = id === 'local';
    const name = local ? 'launchers.json' : 'station-' + id + '.launchers.json';
    const mapping = local ? { telegram: exe } : { discord: exe, steam: join(folder, 'Missing.exe') };
    const file = join(overrides, name);
    writeFileSync(file, JSON.stringify(mapping), { flag: 'wx' });
    files.push(file);
  }
  return markers;
}

async function clean(files, folders) {
  for (const path of files.reverse()) {
    if (!existsSync(path)) continue;
    check(lstatSync(path).isFile());
    // A framework-dependent probe may still be releasing its own executable on Windows.
    for (let attempt = 0; ; attempt++) {
      try { unlinkSync(path); break; }
      catch (error) {
        if (attempt === 20 || !['EPERM', 'EBUSY'].includes(error.code)) throw error;
        await delay(100);
      }
    }
  }
  for (const path of folders.reverse()) rmdirSync(path);
}

async function test() {
  const root = mkdtempSync(join(tmpdir(), 'yorikado-launch-'));
  const files = [], folders = [root];
  try {
    const markers = prepare(root, files, folders);
    const artifacts = resolve(__dirname, '../artifacts');
    mkdirSync(artifacts, { recursive: true });
    const dir = mkdtempSync(join(artifacts, 'station-launch-'));
    const expected = { '07': 0, '08': 0, local: 0 };

    function matches() {
      for (const [id, file] of Object.entries(markers)) {
        if (expected[id] === 0) check(!existsSync(file));
        else if (!existsSync(file) || readFileSync(file, 'utf8') !== 'start\r\n'.repeat(expected[id])) return false;
      }
      return true;
    }

    async function unchanged() {
      check(matches());
      await delay(500);
      check(matches());
    }

    await runStationTest(true, async ({ step, ui, open, capture, issue, redeem, verify, restart, restoreFromBackup, end }) => {
      async function launch(id) {
        step('confirm counters before click ' + id);
        check(matches());
        await ui(id, 'LAUNCH');
        expected[id]++;
        step('single station-specific marker ' + id);
        const until = performance.now() + 10000;
        while (!matches() && performance.now() < until) await delay(50);
        await unchanged();
      }

      async function checkApps(id, navigate = true) {
        await ui(id, navigate ? 'APPS' : 'APPREADY');
        await ui(id, 'MISSING');
      }

      for (const id of ids) await open(id);
      for (const id of ids) {
        await ui(id, 'FREE');
        await ui(id, 'APPLOCKED');
      }
      await unchanged();

      const first = await issue('07', 60);
      await ui('07', 'APPLOCKED');
      await unchanged();
      const a = await redeem(first);
      await checkApps('07');
      await ui('08', 'APPLOCKED');
      await unchanged();
      await launch('07');
      await verify(a);
      await ui('08', 'FREE');
      console.log('PASS free and issued guests cannot launch, an active 07 click started only its own probe');

      const second = await issue('08', 120);
      await ui('08', 'APPLOCKED');
      await unchanged();
      const b = await redeem(second);
      await checkApps('08');
      await checkApps('07', false);
      await unchanged();
      await launch('08');
      const visits = [a, b];
      for (const visit of visits) {
        await verify(visit);
        await capture(visit.stationId, dir, 'apps');
      }
      console.log('PASS 08 used a separate probe, missing Steam and unconfigured Telegram disabled on both stations');

      await restart(visits, async () => {
        for (const id of ids) {
          await ui(id, 'APPSTALE');
          await capture(id, dir, 'stale');
        }
        await unchanged();
      });
      for (const id of ids) await checkApps(id, false);
      await unchanged();
      await launch('07');
      console.log('PASS launch disabled offline, both apps views recovered without auto-launch, 07 clicked once again');

      await restoreFromBackup(visits);
      await unchanged();
      for (const id of ids) {
        await checkApps(id);
        await capture(id, dir, 'apps');
      }
      await unchanged();
      console.log('PASS offline restore kept both visits and deadlines, no launch while reopening apps');

      const free07 = await end(a);
      await ui('07', 'APPLOCKED');
      await verify(b);
      await checkApps('08', false);
      await unchanged();
      await launch('08');
      await verify(free07);
      const free08 = await end(b);
      await verify(free08);
      for (const id of ids) await ui(id, 'APPLOCKED');
      await unchanged();
      console.log('PASS ending 07 preserved 08 launch access, both locked after ending their visits');
    }, undefined, root);
    if (process.exitCode) return;
    check(expected['07'] === 2 && expected['08'] === 2);
    await unchanged();
    console.log('PASS exactly two stub starts per station, no ordinary launcher or automatic repeat');
    console.log('PASS station-launch screenshots in', dir);
  } finally {
    await clean(files, folders);
  }
}

test().catch(() => {
  // Do not echo paths, settings, process diagnostics, credentials or command payloads.
  console.error('FAIL isolated station launch setup, verification or cleanup');
  process.exitCode = 1;
});
