const { test } = require('node:test');
const assert = require('node:assert/strict');
const { EventEmitter } = require('node:events');
const { listenForBrowser, localPortPair, waitForBackend } = require('./helpers/backend-startup.cjs');

const running = () => Object.assign(new EventEmitter(), {exitCode: null, signalCode: null});
const ok = data => ({ok: true, json: async () => data});
const health = {app: 'DeadlockTranslate', port: 12345, httpsPort: 23456};
const probe = (child, request, timeoutMs) =>
    waitForBackend(child, health.port, health.httpsPort, {request, timeoutMs});

test('reserve two distinct ports before releasing either', async () => {
    const [http, tls] = await localPortPair();
    assert.ok(http > 0 && tls > 0 && http !== tls);
});
test('browser fixtures reject a low port and recover from a collision without releasing the first server', async () => {
    const net = require('node:net');
    const first = net.createServer(), second = net.createServer();
    try {
        const occupied = await listenForBrowser(first);
        const attempts = [6666, occupied];
        const port = await listenForBrowser(second, () => attempts.shift() ?? require('node:crypto').randomInt(20000, 45000));
        assert.ok(first.listening && second.listening && port >= 20000 && port < 45000 && port !== occupied);
        assert.equal(second.listenerCount('error'), 0);
        assert.equal(attempts.length, 0);
    } finally {
        for (const server of [first, second]) if (server.listening) await new Promise(r => server.close(r));
    }
});
test('transient refusal recovers only on a matching health response', async () => {
    let tries = 0;
    const child = running();
    await probe(child, async (url, options) => {
        assert.equal(url, 'http://localhost:12345/health');
        assert.equal(options.redirect, 'error');
        if (++tries === 1) throw new Error('ECONNREFUSED');
        return ok(health);
    });
    assert.equal(tries, 2);
    assert.equal(child.listenerCount('error'), 0);
});
test('exit, signal or spawn error aborts without another request', async () => {
    for (const reason of ['exit', 'signal', 'spawn']) {
        const child = running();
        let tries = 0;
        await assert.rejects(probe(child, async () => {
            tries++;
            if (reason === 'exit') child.exitCode = 1;
            if (reason === 'signal') child.signalCode = 'SIGTERM';
            if (reason === 'spawn') child.emit('error', {code: 'ENOENT'});
            throw new Error('ECONNREFUSED');
        }), /before readiness: (1|SIGTERM)|spawn failed: ENOENT/);
        assert.equal(tries, 1);
    }
});
test('wrong listener cannot be treated as ready', async () => {
    for (const changed of [{app:'other'}, {port:12346}, {httpsPort:23457}])
        await assert.rejects(probe(running(), async () => ok({...health, ...changed})), /Unexpected backend/);
});
test('deadline stops requests and cannot fall through to login', async () => {
    await assert.rejects(probe(running(), async () => { throw new Error('ECONNREFUSED'); }, 50),
        /readiness timed out: ECONNREFUSED/);
});
