// Usage: node tools/Test-PortablePair.cjs <unpacked Client/Server kit under Windows TEMP>
// Invoke Node by absolute path with no DOTNET_* variables or .NET SDK on PATH.
const { execFile } = require('node:child_process');
const { existsSync, mkdirSync, mkdtempSync, realpathSync } = require('node:fs');
const { tmpdir } = require('node:os');
const { basename, isAbsolute, join, relative, resolve, sep } = require('node:path');
const { promisify } = require('node:util');
const { runStationTest, check, localTime } = require('./StationTestKit.cjs');

function checkEnvironment() {
  check(process.platform === 'win32' && process.argv.length === 3);
  check(!Object.keys(process.env).some(key => /^DOTNET_/i.test(key)));
  for (const entry of process.env.PATH.split(';').filter(Boolean)) {
    const dir = entry.trim().replace(/^"|"$/g, '');
    check(/^[A-Z]:[\\/]/i.test(dir) && !existsSync(join(dir, 'dotnet.exe')) && !existsSync(join(dir, 'dotnet.dll')));
  }
  const supplied = resolve(process.argv[2]);
  check(/^[A-Z]:\\/i.test(supplied));
  const root = realpathSync.native(supplied);
  const path = relative(realpathSync.native(tmpdir()), root);
  check(!isAbsolute(path) && !path.split(sep).includes('..') && / /.test(path) && /[\u0400-\u04ff]/.test(path));
  for (const part of ['Client', 'Server']) {
    check(existsSync(join(root, part, 'coreclr.dll')) && !existsSync(join(root, part, 'overrides')));
  }
  return root;
}

// Pass Unicode paths as environment strings. The command itself is constant ASCII.
// Inspect only the current children of this test, including the new PIDs after restore.
async function checkModules(root, { processId, step }) {
  step('verify bundled EXEs and loaded coreclr modules');
  const shell = join(process.env.SystemRoot, process.arch === 'ia32' ? 'Sysnative' : 'System32',
    'WindowsPowerShell', 'v1.0', 'powershell.exe');
  const script = `
    $ErrorActionPreference = 'Stop'
    function Confirm-YorikadoRuntime([int] $ProcessId, $Part, $Exe) {
      $process = Get-Process -Id $ProcessId
      $folder = Join-Path $env:YORIKADO_TEST_KIT $Part
      $runtime = @($process.Modules | Where-Object { $_.ModuleName -ieq 'coreclr.dll' })
      if ($process.MainModule.FileName -ine (Join-Path $folder $Exe) -or $runtime.Count -ne 1 -or
          $runtime[0].FileName -ine (Join-Path $folder 'coreclr.dll')) { exit 1 }
    }
    Confirm-YorikadoRuntime $env:YORIKADO_TEST_SERVER 'Server' 'Yorikado.Server.exe'
    Confirm-YorikadoRuntime $env:YORIKADO_TEST_07 'Client' 'Yorikado.exe'
    Confirm-YorikadoRuntime $env:YORIKADO_TEST_08 'Client' 'Yorikado.exe'
  `;
  await promisify(execFile)(shell, ['-NoProfile', '-NonInteractive', '-Command', script], {
    windowsHide: true, timeout: 15000,
    env: { ...process.env, YORIKADO_TEST_KIT: root, YORIKADO_TEST_SERVER: String(processId('server')),
      YORIKADO_TEST_07: String(processId('07')), YORIKADO_TEST_08: String(processId('08')) }
  });
  console.log('PASS server and both WPF processes loaded their own packaged coreclr.dll');
}

async function captureActive({ step, capture, select, desk }, dir, visit, restored) {
  step('active portable screenshots');
  for (const id of ['07', '08']) await capture(id, dir);
  await select(visit.stationId, 'active');
  const deadline = await desk.locator('#active [data-deadline]').textContent();
  check(deadline.startsWith(localTime(visit.endsAtUtc).slice(0, 5)));
  const name = (restored ? 'restored-' : '') + 'desk-' + visit.stationId + '-active.png';
  await captureDesk(desk, dir, name);
}

async function captureDesk(desk, dir, name) {
  await desk.evaluate(() => document.fonts.ready);
  check(await desk.evaluate(() => !document.querySelector('input[type=password], #password')
    && !document.querySelector('#issued-code')?.textContent.trim()
    && !document.querySelector('#code')?.value));
  await desk.screenshot({
    path: join(dir, name), fullPage: true,
    style: '#issued-code, #password, #code, input[type=password] { visibility: hidden !important; }'
  });
}

async function visitShift({ step, desk, readDesk }, dir, close) {
  step(close ? 'close and reconcile shift' : 'start empty shift');
  await desk.locator('#open-shift').click();
  const shift = desk.locator('#shift-dialog');
  if (close) {
    await shift.locator('#shift-total[data-kopecks="36000"]').waitFor();
    await shift.locator('#end-shift').click();
    await shift.locator('#confirm-shift').click();
    await shift.locator('#shift-report[data-status="closed"] #shift-total[data-kopecks="36000"]').waitFor();
    const { activeNumber, report } = await readDesk('shift');
    check(activeNumber === null && report.count === 3 && report.entries.length === 3 &&
      report.minutes === 120 && report.amountKopecks === 36000);
    await captureDesk(desk, dir, 'desk-shift-closed.png');
    console.log('PASS closed shift reconciled three operations, 120 minutes, 360 rubles');
  } else {
    await shift.locator('#start-shift').click();
    await shift.locator('#shift-total[data-kopecks="0"]').waitFor();
    check((await readDesk('shift')).activeNumber === 1);
  }
  await shift.locator('#dismiss-shift').click();
  await shift.waitFor({ state: 'hidden' });
}

async function exercise(kit, root, dir, restore) {
  const { desk, open, ui, select, snapshot, readDesk, issue, redeem, verify, extend, restoreFromBackup, end } = kit;
  for (const id of ['07', '08']) await open(id);
  for (const id of ['07', '08']) {
    await ui(id, 'FREE');
    await select(id, 'free');
    const station = await snapshot(id);
    check(station.stationOnline && !station.sessionId && station.status === 'free');
    check((await readDesk(id + '/operations')).length === 0);
  }
  await checkModules(root, kit);
  if (!restore) await visitShift(kit, dir, false);
  const a = await redeem(await issue('07', 30));
  let b = await redeem(await issue('08', 60));
  check(a.sessionId !== b.sessionId && a.endsAtUtc !== b.endsAtUtc);
  await verify(a);

  if (restore) {
    const history = async () => JSON.stringify(await Promise.all(['07', '08'].map(id => readDesk(id + '/operations'))));
    const before = await history();
    await restoreFromBackup([a, b]);
    await checkModules(root, kit);
    check(await history() === before);
    console.log('PASS backup, verify and restore into a fresh directory, new credentials, same visits, deadlines and history');
  } else {
    b = await extend(b);
    await verify(a);
    console.log('PASS two WPF visits, only 08 extended by 30 minutes');
  }

  await captureActive(kit, dir, restore ? a : b, restore);
  if (!restore) {
    await visitShift(kit, dir, true);
    await verify(a);
    await verify(b);
  }
  const [first, second] = restore ? [b, a] : [a, b];
  const free = await end(first);
  await verify(second);
  await verify(await end(second));
  await verify(free);
  kit.step('operator logout and browser shutdown');
  const origin = new URL(desk.url()).origin;
  await desk.locator('#sign-out').click();
  await desk.waitForURL(origin + '/login');
  const denied = await desk.request.get(origin + '/api/desk/07', { maxRedirects: 0 });
  try { check(denied.status() === 401); } finally { await denied.dispose(); }
  const browser = desk.context().browser();
  await browser.close();
  check(!browser.isConnected());
  console.log('PASS separate confirmed endings, both WPF windows free, operator signed out, Chrome closed');
}

async function test() {
  const root = checkEnvironment();
  console.log('PASS clean process environment, external TEMP path with spaces and Cyrillic');
  const artifacts = resolve(__dirname, '../artifacts');
  mkdirSync(artifacts, { recursive: true });
  const dir = mkdtempSync(join(artifacts, 'portable-pair-'));
  // Each invocation has its own operator, profiles, server, WPF processes, browser and data.
  for (const restore of [false, true]) {
    await runStationTest(true, kit => exercise(kit, root, dir, restore));
    if (process.exitCode) return;
    console.log('PASS portable ' + (restore ? 'restore' : 'visit') + ' run closed cleanly via --stop-on-stdin-close');
  }
  console.log('PASS portable-pair screenshots in artifacts/' + basename(dir));
}

test().catch(() => {
  console.error('FAIL portable environment, unpacked kit or screenshot directory');
  process.exitCode = 1;
});
