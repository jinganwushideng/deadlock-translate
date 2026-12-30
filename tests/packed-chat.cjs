// Invoked by release_gate.py only, with a new profile on a private test port.
// Step the actual packed JS with simulated Panorama controls and route every
// chat packet to the matching local EXE. Never enqueue a send or a translation.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const world = require('./helpers/chat-world.cjs');
const { attach, shown } = require('./helpers/term-hints.cjs');

async function run() {
    const port = Number(process.argv[2]);
    assert(Number.isInteger(port) && port > 1024 && port <= 65535);
    const origin = 'http://localhost:' + port;
    const root = path.resolve(__dirname, '..');
    const key = fs.readFileSync(path.join(root, 'artifacts/pairing.key'), 'utf8').trim();
    const source = fs.readFileSync(path.join(root, 'artifacts/gate-vpk/dlt_chat.js'), 'utf8');
    const {buildId} = JSON.parse(fs.readFileSync(path.join(root, 'build-info.json'), 'utf8'));
    async function local(route, options = {}) {
        const response = await fetch(origin + route, {...options, redirect:'manual', signal:AbortSignal.timeout(8000)});
        assert.equal(response.status, 200, 'local fixture HTTP status ' + response.status);
        return response.json();
    }
    assert.equal((await local('/health')).buildId, buildId);
    const login = await local('/control/' + key + '/session', {method:'POST'});
    assert(login.url.startsWith(origin + '/settings/'));
    const page = await fetch(login.url, {redirect:'manual', signal:AbortSignal.timeout(8000)});
    const cookie = page.headers.get('set-cookie')?.split(';')[0];
    await page.body?.cancel();
    assert(cookie?.startsWith('dlt-session='));
    const headers = {Cookie:cookie, Origin:origin, 'Content-Type':'application/json', 'X-DLT-Request':'1'};
    let config = await local('/api/config', {headers});
    const w = world(source, w => {
        attach(w);
        w.holdBridge = true;
    });
    let cursor = 0, full = 0, compact = 0, drafts = 0;
    const sessions = new Set();
    async function step(n) {
        for (let i = 0; i < n; i++) {
            while (cursor < w.packets.length) {
                const p = w.packets[cursor++];
                assert.equal(p.clientBuildId, buildId);
                assert(!p.messages.length && !p.outgoing.length && !p.openSettings);
                const reply = await local('/game/' + key, {
                    method:'POST', headers:{Origin:origin, 'Content-Type':'application/json'}, body:JSON.stringify(p)
                });
                assert.equal(reply.session, p.session);
                assert.equal(reply.seq, p.seq);
                sessions.add(p.session);
                if (p.draftText) drafts++;
                if (reply.config) full++;
                else {
                    assert(p.configStamp > 0 && p.configStamp === reply.configStamp);
                    compact++;
                }
                w.bridge.title = 'DLT:' + JSON.stringify(reply);
            }
            w.step(1, 50);
        }
    }
    async function save(patch) {
        config = await local('/api/config', {
            method:'PUT', headers:{...headers, 'If-Match':config.revision},
            body:JSON.stringify({...config.settings, ...patch})
        });
        for (const [k, v] of Object.entries(patch)) assert.deepEqual(config.settings[k], v, k);
        await step(55);
    }
    function labels() { return shown(w).map(card => card[0]); }
    async function type(text) {
        w.changeInput(text);
        await step(24);
        return labels();
    }
    w.open();
    await step(50);
    for (const [input, expected] of [
        ['佩吉', ['Paige']], ['Paige', ['Paige']], ['peggy', ['Paige']], ['书虫', ['Paige']],
        ['婆婆在右边', ['Baba']], ['啊紫来了', ['Violet']], ['护士没大', ['Nurse Harrow']],
        ['我婆婆今天来家里', []], ['护士今天上夜班', []],
        ['佩吉、婆婆、护士、阿紫、鼠王、蓝牛、薇妲', ['Paige','Baba','Nurse Harrow','Violet','Rat King','Abrams']]
    ]) assert.deepEqual((await type(input)).map(row => row[1]), expected, input);
    await save({heroNameCorrection:false});
    assert.deepEqual((await type('佩吉')).map(row => row[1]), ['Paige']);
    await save({disabledTermSources:['佩吉']});
    assert.deepEqual(labels(), []);
    assert.deepEqual((await type('peggy')).map(row => row[1]), ['Paige']);
    await save({heroNameCorrection:true, disabledTermSources:[]});
    for (const [text, names] of [
        ['佩吉在右边', ['Paige']],
        ['佩吉 出一个天谴圣物', ['Paige','Cursed Relic']],
        ['来一个天谴行不行', ['Cursed Relic']],
        ['飞天狙出个法反防止天谴', ['Vindicta','Counterspell','Cursed Relic']],
        ['飞天狙出驱散、防止天锤', ['Vindicta','Dispel Magic','Knockdown']],
        ['来个天谴、驱散、法反行不行？', ['Cursed Relic','Dispel Magic','Counterspell']]
    ]) {
        await type('');
        let visible = false;
        for (let i = 1; i <= text.length; i++) {
            w.changeInput(text.slice(0, i));
            for (let j = 0; j < 10; j++) {
                await step(1);
                const cards = labels();
                if (visible) assert(cards.length, 'hint disappeared while typing ' + text);
                visible = cards.length > 0;
            }
        }
        assert.deepEqual(labels().map(row => row[1]), names);
    }
    assert.equal((await type('闪现')).length, 1);
    await save({disabledTermSources:['闪现']});
    assert.deepEqual(labels(), []);
    for (const term of ['跳刀','传送石']) assert.equal((await type(term)).length, 1, term);
    assert.equal((await type('法反'))[0][1], 'Counterspell');
    await save({outgoingTermHintDisplay:'zh'});
    assert(labels()[0].length === 1 && !labels()[0][0].includes('Counterspell'));
    await save({outgoingTermHintDisplay:'en'});
    assert(labels()[0].length === 1 && labels()[0][0].includes('Counterspell'));
    await save({outgoingTermHintDisplay:'bilingual'});
    assert.equal(labels()[0][1], 'Counterspell');
    await save({outgoingEnabled:false});
    assert.deepEqual(labels(), []);
    await save({outgoingEnabled:true});
    assert.equal(labels()[0][1], 'Counterspell');
    w.match++;
    await step(90);
    assert.equal((await type('驱散'))[0][1], 'Dispel Magic');
    assert.equal(sessions.size, 2);
    assert(full > 0 && compact > 10 && drafts > 10);
    console.log(JSON.stringify({buildId, full, compact, drafts, sessions:sessions.size}));
}
run().catch(error => { console.error(error.message); process.exitCode = 1; });
