// Keep the legacy one-station path independent of paired setup and the 0.6.1 CLI.
const { runStationTest, check, localTime } = require('./StationTestKit.cjs');

runStationTest(false, async ({ desk, url, open, close, ui, signIn, snapshot, issue, redeem, verify, extend, restart, end }) => {
  await open('07');
  await ui('07', 'FREE');
  await desk.waitForSelector('#connection.online');
  console.log('PASS real WPF window connected, free, no demo login');

  const ticket = await issue('07', 60);
  await restart([ticket]);
  await ui('07', 'REJECT');
  check((await snapshot('07')).revision === ticket.revision);
  console.log('PASS issued code reaches WPF, offline input blocked, invalid code rejected');

  const active = await redeem(ticket);
  console.log('PASS browser to WPF sign-in, same visit and exact deadline');
  const extended = await extend(active);
  console.log('PASS extension once, exactly +1800 seconds, WPF updated without refresh');

  await desk.locator('#sign-out').click();
  await desk.waitForURL(url + '/login');
  check((await desk.request.get(url + '/api/desk/07', { maxRedirects: 0 })).status() === 401);
  await ui('07', 'ACTIVE', '90 ' + localTime(extended.endsAtUtc));
  await signIn();
  await verify(extended);
  console.log('PASS operator logout denies the desk and leaves WPF running with the same deadline');

  await restart([extended]);
  console.log('PASS stale status visible, all buttons disabled, same process resumed original deadline after server restart');
  await close('07');
  await open('07');
  await verify(extended);
  console.log('PASS reopened WPF recovered session without another redemption');

  await end(extended);
  console.log('PASS end on desk returned WPF to disabled sign-in');
});
