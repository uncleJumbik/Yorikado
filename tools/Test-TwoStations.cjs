// Usage: node tools/Test-TwoStations.cjs <directory containing Client/ and Server/>
const { resolve, join } = require('node:path');
const { mkdirSync, mkdtempSync } = require('node:fs');
const { runStationTest, check, localTime } = require('./StationTestKit.cjs');

runStationTest(true, async ({ step, capture, desk, readDesk, snapshot, open, close, ui, select,
  issue, redeem, verify, extend, restart, restoreFromBackup, end }) => {
  const root = resolve(__dirname, '../artifacts');
  mkdirSync(root, { recursive: true });
  const dir = mkdtempSync(join(root, 'two-stations-'));

  async function captureDesk(name) {
    step('capture ' + name);
    await desk.evaluate(() => document.fonts.ready);
    check(await desk.evaluate(() => !document.querySelector('input[type=password], #password')
      && !document.querySelector('#issued-code')?.textContent.trim()
      && !document.querySelector('#code')?.value));
    await desk.screenshot({
      path: join(dir, name), fullPage: true,
      style: '#issued-code, #password, #code, input[type=password] { visibility: hidden !important; }'
    });
  }

  async function quote(kopecks) {
    step('visible quote in kopecks');
    await desk.locator('#quote[data-kopecks="' + kopecks + '"]').filter({ hasText: /\S/ }).waitFor();
  }

  // Newest first in the UI. Each amount uses the hourly rate at the time of the operation.
  const expected = {
    '07': [{ action: 'issue', minutes: 60, hourlyKopecks: 18000, amountKopecks: 18000 }],
    '08': [
      { action: 'extend', minutes: 30, hourlyKopecks: 24150, amountKopecks: 12075 },
      { action: 'issue', minutes: 120, hourlyKopecks: 18000, amountKopecks: 36000 }
    ]
  };

  async function inspectOperations(id) {
    await select(id, 'active');
    step('operations list ' + id);
    await desk.locator('#open-operations').click();
    const rows = desk.locator('#operations-list li');
    await desk.locator('#operations-list li[data-kopecks]').nth(expected[id].length - 1).waitFor();
    const amounts = await rows.evaluateAll(items => items.map(item => item.dataset.kopecks));
    check(amounts.length === expected[id].length);
    check(expected[id].every((item, index) => amounts[index] === String(item.amountKopecks)));
    if (id === '08') await captureDesk('operations-08.png');
    await desk.locator('#close-operations').click();
    await desk.locator('#operations-list').waitFor({ state: 'hidden' });
  }

  async function readBilling() {
    check((await snapshot('08')).tariff.hourlyKopecks === 24150);
    const history = [];
    for (const id of ['07', '08']) {
      step('persisted operations ' + id);
      const rows = await readDesk(id + '/operations');
      check(Array.isArray(rows) && rows.length === expected[id].length);
      for (const item of expected[id]) {
        const row = rows.find(entry => entry.action === item.action);
        check(row?.stationId === id && row.tariffName === 'Тестовый' && row.minutes === item.minutes);
        check(row.hourlyKopecks === item.hourlyKopecks && row.amountKopecks === item.amountKopecks);
        check(Number.isInteger(row.tariffRevision) && Number.isFinite(Date.parse(row.atUtc)));
        const { stationId, action, minutes, amountKopecks, tariffRevision, atUtc } = row;
        history.push({ stationId, action, minutes, amountKopecks, tariffRevision, atUtc });
      }
    }
    return history;
  }

  const shift = desk.locator('#shift-dialog');
  async function openShift() {
    await desk.locator('#open-shift').click();
    await shift.waitFor();
  }

  async function dismissShift() {
    await shift.locator('#dismiss-shift').click();
    await shift.waitFor({ state: 'hidden' });
  }

  // Reconcile independently recorded station operations, including absent station/action pairs.
  function reconcile(summary, operations) {
    check(summary.count === operations.length);
    check(summary.minutes === operations.reduce((sum, item) => sum + item.minutes, 0));
    check(summary.amountKopecks === operations.reduce((sum, item) => sum + item.amountKopecks, 0));
  }

  async function checkReport(operations, closed) {
    step(closed ? 'closed shift reconciliation' : 'active shift reconciliation');
    if (closed) await shift.locator('#shift-report[data-status="closed"]').waitFor();
    else await shift.locator('#end-shift').waitFor();
    await shift.locator('#shift-total[data-kopecks="66075"]').filter({ hasText: /\S/ }).waitFor();
    const state = await readDesk('shift');
    if (closed) check(state.activeNumber === null && state.lastNumber === 1 && state.revision === 2);
    else check(state.activeNumber === 1);
    const report = state.report;
    check(report.number === 1 && report.rows.length === 4 && report.amountKopecks === 66075);
    check(Number.isFinite(Date.parse(report.openedAtUtc)));
    if (closed) check(Date.parse(report.closedAtUtc) >= Date.parse(report.openedAtUtc));
    else check(report.closedAtUtc == null);
    reconcile(report, operations);
    const table = shift.locator('#shift-report');
    check(await table.locator('[data-station][data-action][data-kopecks]').count() === 4);
    for (const id of ['07', '08']) {
      for (const action of ['issue', 'extend']) {
        const row = report.rows.find(r => r.stationId === id && r.action === action);
        check(row);
        reconcile(row, operations.filter(item => item.stationId === id && item.action === action));
        await table.locator('[data-station="' + id + '"][data-action="' + action +
          '"][data-kopecks="' + row.amountKopecks + '"]').waitFor();
      }
    }
    return report;
  }

  async function verifyClosedShift(billing, previous, screenshot) {
    const current = await readBilling();
    check(JSON.stringify(current) === JSON.stringify(billing));
    await openShift();
    const report = await checkReport(current, true);
    check(report.openedAtUtc === previous.openedAtUtc && report.closedAtUtc === previous.closedAtUtc);
    if (screenshot) await captureDesk(screenshot);
    await dismissShift();
  }

  await open('07');
  await open('08');
  await ui('07', 'FREE');
  await ui('08', 'FREE');
  console.log('PASS two distinct WPF windows connected to their assigned stations');

  step('start first shift before issuing time');
  await openShift();
  await shift.locator('#start-shift').click();
  await shift.locator('#end-shift').waitFor();
  await shift.locator('#shift-total[data-kopecks="0"]').waitFor();
  const initial = await readDesk('shift');
  check(initial.activeNumber === 1);
  reconcile(initial.report, []);
  await dismissShift();
  console.log('PASS first shift opened with no operations and a zero total');

  const ticket07 = await issue('07', 60, () => quote(18000));
  const ticket08 = await issue('08', 120, () => quote(36000));
  check(ticket07.sessionId !== ticket08.sessionId && ticket07.code !== ticket08.code);
  await verify(ticket07);
  const active07 = await redeem(ticket07);
  await verify(ticket08);
  const active08 = await redeem(ticket08);
  check(active07.endsAtUtc !== active08.endsAtUtc);
  await verify(active07);
  console.log('PASS two desk tickets redeemed by their own WPF clients, different durations and deadlines');

  await select('08', 'active');
  check(await desk.locator('[name=minutes]:checked').inputValue() === '30');
  await quote(9000);
  step('edit hourly rate in rubles');
  await desk.locator('#edit-tariff').click();
  await desk.locator('#hourly-price').fill('241,50');
  await captureDesk('tariff-edit.png');
  await desk.locator('#save-tariff').click();
  await quote(12075);
  await captureDesk('tariff-preview.png');
  console.log('PASS issue quotes for 60 and 120 minutes, updated half-hour quote from 9000 to 12075 kopecks');

  const extended08 = await extend(active08);
  await verify(active07);
  console.log('PASS station 08 gained exactly 30 minutes once, station 07 stayed unchanged');

  await inspectOperations('08');
  await inspectOperations('07');
  const billing = await readBilling();
  console.log('PASS isolated operation lists, original issue amounts and new extension rate');

  await openShift();
  const opened = await checkReport(billing, false);
  check(opened.openedAtUtc === initial.report.openedAtUtc);
  await captureDesk('shift-open.png');
  step('close shift while both stations are active');
  await shift.locator('#end-shift').click();
  await shift.locator('#shift-confirm').waitFor();
  check((await shift.locator('#shift-confirm').innerText()).includes('Гостевые сеансы продолжатся'));
  await captureDesk('shift-confirm.png');
  await desk.locator('#confirm-shift').click();
  const closed = await checkReport(billing, true);
  check(closed.openedAtUtc === opened.openedAtUtc);
  await captureDesk('shift-closed.png');
  await shift.locator('#shift-detail summary').click();
  check(await shift.locator('#shift-entries li').count() === billing.length);
  const inline = await shift.locator('#shift-entries strong').allTextContents();
  check(inline.map(text => text.replace(/\D/g, '')).sort().join() === ['180','360','12075'].sort().join());
  await shift.locator('#shift-detail summary').click();
  await dismissShift();
  await verify(active07);
  await verify(extended08);
  console.log('PASS shift matched 3 operations, 210 minutes and 66075 kopecks, both WPF sessions unchanged');

  for (const visit of [active07, extended08]) {
    const id = visit.stationId;
    await select(id, 'active');
    await desk.waitForSelector('#active');
    check((await desk.locator('h1').innerText()).trim() === 'Станция ' + id);
    check(await desk.locator('a[href="/station/07"]').isHidden());
    const deadline = await desk.locator('#active [data-deadline]').textContent();
    check(deadline.startsWith(localTime(visit.endsAtUtc).slice(0, 5)));
    await capture(id, dir);
    await captureDesk('desk-' + id + '-active.png');
  }
  console.log('PASS both active WPF windows and desk views captured in', dir);

  await select('07', 'active');
  await close('07');
  step('independent station heartbeats');
  await desk.waitForSelector('#connection.offline', { timeout: 20000 });
  const offline = await snapshot('07');
  check(offline.stationOnline === false && offline.revision === active07.revision &&
    offline.endsAtUtc === active07.endsAtUtc && offline.sessionId === active07.sessionId);
  check((await snapshot('08')).stationOnline === true);
  await captureDesk('desk-07-disconnected.png');
  await verify(extended08);
  await open('07');
  await desk.waitForSelector('#connection.online');
  check((await snapshot('07')).stationOnline === true);
  console.log('PASS only 07 went offline, 08 stayed online, 07 reconnected without changing the visit');
  await verify(active07);
  await verify(extended08);
  console.log('PASS station 07 reopened on its original deadline while station 08 kept running');

  await restart([active07, extended08]);
  await verifyClosedShift(billing, closed);
  console.log('PASS both WPF clients recovered after server restart and desk required a new sign-in');

  await restoreFromBackup([active07, extended08]);
  await verifyClosedShift(billing, closed, 'restored-shift.png');
  for (const id of ['07', '08']) await capture(id, dir);
  console.log('PASS verified offline backup restored both WPF visits, deadlines, rate, operations and closed shift with new credentials');

  const free08 = await end(extended08);
  await verify(active07);
  console.log('PASS ending station 08 left station 07 active on the same revision and deadline');
  await end(active07);
  await verify(free08);
  await verifyClosedShift(billing, closed);
  console.log('PASS closed shift stayed intact in the API and desk after restart and both guest departures');
  console.log('PASS hourly rate and operation history persisted across restart and both session endings');
  console.log('PASS both stations returned to free, both WPF sign-in forms disabled');
});
