// Helpers for the isolated loopback integration tests. Never return process
// output or Playwright exceptions to the caller, even on a failed sign-in.
const { spawn } = require('node:child_process');
const { randomBytes } = require('node:crypto');

async function setupOperator(serverExe, dataDir) {
  try {
    const password = randomBytes(24).toString('base64url');
    const child = spawn(serverExe, ['--setup-operator', '--data-dir', dataDir], {
      windowsHide: true, stdio: ['pipe', 'ignore', 'ignore'], timeout: 30000
    });
    let failed = false;
    child.on('error', () => { failed = true; });
    child.stdin?.on('error', () => { failed = true; });
    const closed = new Promise(done => child.once('close', done));
    child.stdin?.end(password + '\n' + password + '\n', 'ascii');
    if (await closed !== 0 || failed) throw new Error();
    return password;
  } catch {
    throw new Error('Operator setup failed');
  }
}

async function loginOperator(deskPage, baseUrl, password) {
  try {
    const home = new URL('/', baseUrl);
    if (home.protocol !== 'http:' || home.hostname !== '127.0.0.1') throw new Error();
    await deskPage.goto(home.href);
    await deskPage.waitForURL(new URL('/login', home).href);
    await deskPage.locator('#password').fill(password);
    await deskPage.locator('#sign-in').click();
    await deskPage.locator('#phase').filter({ hasText: /\S/ }).waitFor();
  } catch {
    throw new Error('Operator sign-in failed');
  }
}

module.exports = { setupOperator, loginOperator };
