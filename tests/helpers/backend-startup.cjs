const net = require('node:net');
const {randomInt} = require('node:crypto');

// A system with a low ephemeral range may choose a browser-blocked port (e.g. 6666).
// Bind directly to a high loopback port and keep the lease. Never alter system or browser policy.
async function listenForBrowser(server, choose = () => randomInt(20000, 45000)) {
    for (let attempt = 0; attempt < 32; attempt++) {
        const port = choose();
        if (!Number.isInteger(port) || port < 20000 || port >= 45000) continue;
        try {
            await new Promise((resolve, reject) => {
                const onError = error => { server.off('listening', onReady); reject(error); };
                const onReady = () => { server.off('error', onError); resolve(); };
                server.once('error', onError);
                server.once('listening', onReady);
                server.listen(port, '127.0.0.1');
            });
            return server.address().port;
        } catch (error) {
            if (!['EADDRINUSE', 'EACCES'].includes(error.code)) throw error;
        }
    }
    throw new Error('Could not reserve a local browser test port');
}
const { setTimeout: sleep } = require('node:timers/promises');

// Keep both leases until the pair is selected. Sequential listen/close can return
// the same port twice. The child must bind the ports itself after release.
async function localPortPair() {
    const servers = [net.createServer(), net.createServer()];
    try {
        for (const server of servers) await listenForBrowser(server);
        return servers.map(server => server.address().port);
    } finally {
        await Promise.all(servers.filter(s => s.listening).map(s => new Promise(resolve => s.close(resolve))));
    }
}

// Probe only /health. Never send a login or stop request to an unverified listener.
async function waitForBackend(child, port, httpsPort, {timeoutMs = 20000, request = fetch} = {}) {
    const deadline = performance.now() + timeoutMs;
    let last = 'no response';
    let spawnError;
    const onError = error => { spawnError = error; };
    child.once('error', onError);
    function checkChild() {
        if (spawnError) throw new Error('Backend spawn failed: ' + spawnError.code);
        if (child.exitCode !== null || child.signalCode !== null)
            throw new Error('Backend exited before readiness: ' + (child.exitCode ?? child.signalCode));
    }
    try {
        for (;;) {
            checkChild();
            const left = Math.ceil(deadline - performance.now());
            if (left <= 0) throw new Error('Backend readiness timed out: ' + last);
            let health;
            try {
                const response = await request('http://localhost:' + port + '/health', {
                    signal: AbortSignal.timeout(Math.min(1000, left)), redirect: 'error'
                });
                if (!response.ok) throw new Error('HTTP ' + response.status);
                health = await response.json();
            } catch (error) {
                checkChild();
                last = error.cause?.code ?? error.message;
                await sleep(Math.min(100, left));
                continue;
            }
            checkChild();
            if (health?.app !== 'DeadlockTranslate' || health.port !== port || health.httpsPort !== httpsPort)
                throw new Error('Unexpected backend or port pair at /health');
            return;
        }
    } finally {
        child.off('error', onError);
    }
}

module.exports = { listenForBrowser, localPortPair, waitForBackend };
