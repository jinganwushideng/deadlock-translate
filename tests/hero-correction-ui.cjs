const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {randomBytes} = require('node:crypto');
const fs = require('node:fs');
const net = require('node:net');
const path = require('node:path');
const {setTimeout: delay} = require('node:timers/promises');
const {chromium} = require('playwright');

// Run against isolated development builds with edition-specific app.js and index.html.
const task = process.env.DLT_HERO_UI_OUTPUT || fs.mkdtempSync(path.join(require('node:os').tmpdir(), 'hero-ui-'));
fs.mkdirSync(task, {recursive: true});
const stockTerms = path.join(process.env.DLT_FULL_UI_RUNTIME || '', 'data/terms.json');
const stateRoot = fs.mkdtempSync(path.join(task, 'state-'));
const checks = [];
const blockedRequests = [];
const pageErrors = [];
const stock = JSON.parse(fs.readFileSync(stockTerms, 'utf8'));
const oldSettings = {
    incomingScope: 'all_players',
    incomingTone: 'custom',
    incomingCustomTone: '保留原有接收风格测试',
    outgoingTone: 'custom',
    outgoingCustomTone: 'Keep the existing outgoing tone fixture',
    chineseNameStyle: 'legacy',
    bilingualNames: true,
    voiceInputEnabled: false,
};

function pass(message) {
    console.log(`PASS ${message}`);
    checks.push(message);
}

function freePort() {
    return new Promise((resolve, reject) => {
        const server = net.createServer();
        server.once('error', reject);
        server.listen(0, '127.0.0.1', () => {
            const {port} = server.address();
            server.close(error => error ? reject(error) : resolve(port));
        });
    });
}

function stage(edition, inputRuntime) {
    const runtime = path.join(stateRoot, `${edition}-runtime`);
    fs.cpSync(inputRuntime, runtime, {recursive: true});
    return runtime;
}

async function start(runtime, state, phase) {
    const pairing = randomBytes(24).toString('hex');
    const pairingFile = path.join(state, 'pairing.key');
    fs.writeFileSync(pairingFile, pairing);
    // An invalid disposable key makes LocalHttps decline its listener. Use HTTP only.
    fs.writeFileSync(path.join(state, 'localhost-certificate.dpapi'), 'fixture');
    const httpPort = await freePort();
    let httpsPort = await freePort();
    while (httpsPort === httpPort) httpsPort = await freePort();
    const origin = `http://localhost:${httpPort}`;
    const args = ['--no-shell', '--no-hotkey', '--data-dir', state, '--pairing-file', pairingFile,
        '--port', String(httpPort), '--https-port', String(httpsPort)];
    const log = fs.openSync(path.join(stateRoot, `${phase}.log`), 'w');
    const dll = path.join(runtime, 'DeadlockTranslate.dll');
    const frameworkBuild = fs.existsSync(dll);
    // A newly staged Windows executable may briefly be locked. Retry only
    // launch attempts that failed synchronously before a child was started.
    let child;
    try {
        for (let attempt = 0; !child; attempt++) {
            try {
                child = spawn(frameworkBuild ? 'dotnet' : path.join(runtime, 'DeadlockTranslate.exe'), frameworkBuild ? [dll, ...args] : args, {
                    cwd: runtime, stdio: ['ignore', log, log], windowsHide: true,
                });
            } catch (error) {
                if (error.code !== 'EBUSY' || attempt >= 15) throw error;
                await delay(Math.min(10000, 1500 * (attempt + 1)));
            }
        }
    } finally { fs.closeSync(log); }
    let spawnError;
    child.once('error', error => { spawnError = error; });
    const exited = new Promise(resolve => child.once('exit', resolve));
    async function stop(context) {
        try { if (context && child.exitCode === null) await api(context, origin, 'stop', 'POST', {}); }
        catch {}
        await Promise.race([exited, delay(1500)]);
        if (child.exitCode === null) child.kill();
    }
    try {
        const deadline = Date.now() + 10000;
        while (Date.now() < deadline) {
            if (spawnError || child.exitCode !== null) throw spawnError || Error(`Bridge exited with ${child.exitCode}`);
            try {
                const response = await fetch(`${origin}/health`, {signal: AbortSignal.timeout(500)});
                if (response.ok) {
                    const health = await response.json();
                    assert.equal(health.followingGame, false);
                    assert.equal(health.httpsReady, false);
                    return {origin, pairing, stop, health};
                }
            } catch (error) { if (error instanceof assert.AssertionError) throw error; }
            await delay(100);
        }
        throw Error(`Bridge did not respond: ${phase}`);
    } catch (error) {
        await stop();
        throw error;
    }
}

async function api(context, origin, resource, method = 'GET', data) {
    const response = await context.request.fetch(`${origin}/api/${resource}`, {
        method, data, headers: {Origin: origin, 'X-DLT-Request': '1'},
    });
    const result = {status: response.status(), body: await response.json().catch(() => null)};
    await response.dispose();
    return result;
}

async function openPage(context, bridge, edition, page = null) {
    const session = await context.request.get(`${bridge.origin}/in-game/${bridge.pairing}`);
    assert.equal(session.status(), 200);
    await session.dispose();
    if (!page) {
        page = await context.newPage();
        page.on('pageerror', error => pageErrors.push(`${edition}: ${error.message}`));
    }
    await page.goto(`${bridge.origin}/`);
    const status = edition === 'full' ? '#autoSaveStatus' : '#configSaveBadge';
    await page.waitForFunction(({edition, status}) => {
        const badge = document.querySelector(status);
        return edition === 'full' ? badge?.textContent === '所有更改已保存' : badge?.dataset.state === 'clean';
    }, {edition, status});
    return page;
}

async function checkDraftToggle(page, context, bridge, edition) {
    const nav = edition === 'full' ? 'nav [data-page="outgoing"]' : '[data-lite-page="outgoing"]';
    await page.locator(nav).click();
    const option = page.locator('#outgoingTermHints');
    assert(await option.isChecked());
    for (const enabled of [false,true]) {
        const saved = page.waitForResponse(res => res.url().endsWith('/api/config') && res.request().method() !== 'GET' && res.ok(),{timeout:9000});
        await option.setChecked(enabled);
        await saved;
        assert.equal((await config(context,bridge)).outgoingTermHints,enabled);
    }
    const keys = page.locator('#outgoingTermHintModifier');
    assert.equal(await keys.inputValue(),'LAlt');
    for (const key of ['off','RCtrl','Ctrl+Shift','RAlt','LCtrl','LAlt']) {
        const saved = page.waitForResponse(res => res.url().endsWith('/api/config') && res.request().method() === 'PUT' && res.ok(),{timeout:9000});
        await keys.selectOption(key);
        await saved;
        assert.equal((await config(context,bridge)).outgoingTermHintModifier,key);
    }
    pass(edition + ' draft modifier and disabled mode persist');
    const language = page.locator('#outgoingTermHintDisplay');
    assert.equal(await language.inputValue(), 'bilingual');
    for (const mode of ['zh','en','bilingual']) {
        const saved = page.waitForResponse(res => res.url().endsWith('/api/config') && res.request().method() === 'PUT' && res.ok(),{timeout:9000});
        await language.selectOption(mode);
        await saved;
        assert.equal((await config(context,bridge)).outgoingTermHintDisplay,mode);
    }
    pass(edition + ' draft hints toggle and all three languages persist on disk');
}

async function openGlossary(page, edition) {
    await page.locator(edition === 'full' ? 'nav [data-page="glossary"]' : '[data-lite-page="glossary"]').click();
    await page.locator('#heroNameCorrection').waitFor({state: 'visible'});
    if (edition === 'lite') await page.getByText('词库匹配预览', {exact: true}).click();
}

async function allTerms(context, bridge) {
    const {status, body} = await api(context, bridge.origin, 'terms');
    assert.equal(status, 200);
    return body;
}

async function config(context, bridge) {
    const {status, body} = await api(context, bridge.origin, 'config');
    assert.equal(status, 200);
    return body.settings;
}

async function preview(page, text, direction = 'incoming', provider = 'quality') {
    await page.locator('#termPreviewDirection').selectOption(direction);
    await page.locator('#termPreviewProvider').selectOption(provider);
    await page.locator('#termPreviewText').fill(text);
    const [response] = await Promise.all([
        page.waitForResponse(response => response.url().endsWith('/api/terms/preview') && response.request().method() === 'POST', {timeout: 8000}),
        page.locator('#previewTerms').click(),
    ]);
    assert.equal(response.status(), 200);
    const data = await response.json();
    assert.equal(data.localOnly, true);
    await page.waitForFunction(() => {
        const result = document.querySelector('#termPreviewResult');
        return result.querySelector('p') && !result.textContent.includes('正在本机匹配');
    });
    return {data, payload: response.request().postDataJSON(), result: await page.locator('#termPreviewResult').innerText()};
}

async function previewWithoutOverride(context, bridge, text) {
    const result = await api(context, bridge.origin, 'terms/preview', 'POST', {text, direction: 'incoming'});
    assert.equal(result.status, 200);
    return result.body;
}

async function addDraft(page, sourceValue, targetValue, englishValue) {
    await page.locator('#addTerm').click();
    const row = page.locator('#termRows tr').first();
    await row.getByRole('textbox', {name: '匹配词', exact: true}).fill(sourceValue);
    await row.getByRole('textbox', {name: '中文译名', exact: true}).fill(targetValue);
    await row.getByRole('textbox', {name: '标准英文名', exact: true}).fill(englishValue);
    return row;
}

async function saveTerms(page, context, bridge, alias, display) {
    await page.locator('#saveTerms').click();
    await page.waitForFunction(() => document.querySelector('#termSaveStatus').textContent.includes('已保存'));
    assert((await allTerms(context, bridge)).some(term => term.source === alias && term.target === display));
}

async function checkGlossaryWidth(page, edition) {
    const search=page.locator('#termSearch');
    await search.fill('闪现');
    const toggle=page.locator('#termRows [aria-label="启用 闪现"]');
    assert(await toggle.isChecked());
    const saved=async action=>{
        const [result]=await Promise.all([page.waitForResponse(r=>r.url().endsWith('/api/config') && r.request().method()==='PUT',{timeout:8000}),action()]);
        assert.equal(result.status(),200);
        return (await result.json()).settings.disabledTermSources;
    };
    assert.deepEqual(await saved(()=>toggle.click()),['闪现']);
    await page.locator('#termDisabledOnly').click();
    await search.fill('');
    assert.equal(await page.locator('#termRows tr').count(),1);
    assert(!await toggle.isChecked());
    assert.deepEqual(await saved(()=>page.locator('#restoreTermSources').click()),[]);
    await search.fill('闪现');
    assert(await toggle.isChecked());
    await search.fill('');
    pass(edition+' per-alias toggle, filter and restore');
    for (const viewport of [{width: 1024, height: 768}, {width: 1440, height: 900}]) {
        await page.setViewportSize(viewport);
        assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `${edition} layout at ${viewport.width}`);
    }
}

async function capture(page, file) {
    await page.evaluate(() => document.fonts.ready);
    const viewport = page.viewportSize();
    await page.setViewportSize({width: 1440, height: 1260});
    await page.locator('#heroNameCorrection').evaluate(s => s.closest('label').scrollIntoView({block: 'start'}));
    await page.screenshot({path: path.join(task, file), animations: 'disabled'});
    await page.setViewportSize(viewport);
}

async function fullRegression(context, bridge) {
    let page = await openPage(context, bridge, 'full');
    await checkDraftToggle(page, context, bridge, 'full');
    await openGlossary(page, 'full');
    const correction = page.getByRole('switch', {name: '角色名称智能纠错'});
    assert(await correction.isChecked());
    assert.equal((await config(context, bridge)).heroNameCorrection, true);
    const unauthenticated = await fetch(`${bridge.origin}/api/terms/preview`, {
        method: 'POST', headers: {'Content-Type': 'application/json'}, body: '{}',
    });
    assert.equal(unauthenticated.status, 401);
    const invalid = await api(context, bridge.origin, 'terms/preview', 'POST', {text: '蓝梦没大', heroNameCorrection: 'false'});
    assert.equal(invalid.status, 400);
    pass('Full opens legacy config with the default on; real preview is authenticated and validates the switch type');

    let tested = await preview(page, '蓝梦没大');
    assert.equal(tested.data.correctedText, '岚梦没大');
    assert.match(tested.result, /纠错后：岚梦没大/);
    assert.match(tested.result, /蓝梦 → 岚梦（Haze） · 中文同音/);
    assert.match(tested.result, /暗影（Haze）没大/);
    assert.equal(tested.payload.nameStyle, 'legacy');
    tested = await preview(page, 'Yamto', 'outgoing', 'fast');
    assert.equal(tested.data.corrections[0].english, 'Yamato');
    assert.match(tested.result, /Yamto → 大和（Yamato） · 英文漏字/);
    assert.equal((await preview(page, 'focus Yamto', 'outgoing')).data.corrections.length, 0);
    assert.equal((await preview(page, '蓝梦没大变化')).data.corrections.length, 0);
    pass('Full shows real Chinese and English correction reasons and legacy style; contextual English and ordinary chat are preserved');
    await preview(page, '蓝梦没大');
    await checkGlossaryWidth(page, 'Full');
    await capture(page, 'full-preview.png');

    const draft = await addDraft(page, '蓝梦', '用户测试别名', 'Yamato');
    const oldTerms = await allTerms(context, bridge);
    assert.deepEqual(oldTerms, stock);
    assert.equal((await preview(page, '蓝梦没大')).data.correctedText, '岚梦没大');
    assert.equal(await draft.getByRole('textbox', {name: '中文译名', exact: true}).inputValue(), '用户测试别名');
    let releaseSave;
    const stagedConfigSave = new Promise(resolve => { releaseSave = resolve; });
    await page.route('**/api/config', async route => {
        if (route.request().method() === 'PUT') await stagedConfigSave;
        await route.continue();
    });
    try {
        await correction.uncheck();
        tested = await preview(page, '蓝梦没大');
        assert.equal(tested.payload.heroNameCorrection, false);
        assert.equal(tested.data.corrections.length, 0);
        assert.equal((await config(context, bridge)).heroNameCorrection, true);
        assert.equal((await previewWithoutOverride(context, bridge, '蓝梦没大')).correctedText, '岚梦没大');
        assert.deepEqual(await allTerms(context, bridge), oldTerms);
        pass('Full preview reads unchecked draft before config save, keeps old-client behavior, and leaves the glossary draft untouched');
    } finally {
        releaseSave();
        await page.unroute('**/api/config');
    }
    await page.waitForFunction(() => document.querySelector('#autoSaveStatus')?.textContent === '所有更改已保存');
    assert.equal((await config(context, bridge)).heroNameCorrection, false);
    assert.equal((await previewWithoutOverride(context, bridge, '蓝梦没大')).corrections.length, 0);
    await saveTerms(page, context, bridge, '蓝梦', '用户测试别名');
    const saved = await allTerms(context, bridge);
    assert.deepEqual(saved.filter(term => term.source !== '蓝梦'), stock);
    const persisted = await config(context, bridge);
    for (const key of ['incomingTone', 'incomingCustomTone', 'outgoingTone', 'outgoingCustomTone', 'chineseNameStyle', 'bilingualNames']) {
        assert.equal(persisted[key], oldSettings[key], key);
    }
    await page.locator('#closeSettings').click();
    await page.locator('#reopenSettings').click();
    await page.waitForFunction(() => document.querySelector('#autoSaveStatus')?.textContent === '所有更改已保存');
    await openGlossary(page, 'full');
    assert(!await correction.isChecked());
    tested = await preview(page, '蓝梦没大', 'outgoing');
    assert.equal(tested.data.corrections.length, 0);
    assert.match(tested.data.prepared, /Yamato/);
    await capture(page, 'full-disabled-personal-term.png');
    pass('Full reopens unchecked and keeps both original tones, original name style, stock entries, and its saved personal alias');
    await page.close();
}

async function liteRegression(context, bridge, imported) {
    const page = await openPage(context, bridge, 'lite');
    if(!imported) await checkDraftToggle(page, context, bridge, 'lite');
    await openGlossary(page, 'lite');
    const correction = page.getByRole('switch', {name: '角色名称智能纠错'});
    assert.equal(await correction.isChecked(), !imported);
    const previous = await config(context, bridge);
    assert.equal(previous.heroNameCorrection, !imported);
    for (const key of ['incomingTone', 'incomingCustomTone', 'outgoingTone', 'outgoingCustomTone']) assert.equal(previous[key], oldSettings[key], key);
    if (imported) {
        const importedTerms = await allTerms(context, bridge);
        assert(importedTerms.some(term => term.source === '蓝梦' && term.target === '用户测试别名'));
        await correction.check();
        const tested = await preview(page, '蓝梦没大', 'outgoing', 'quality');
        assert.equal(tested.payload.heroNameCorrection, true);
        assert.equal(tested.data.corrections.length, 0);
        assert.match(tested.data.prepared, /Yamato/);
        await page.locator('#saveLite').click();
        await page.waitForFunction(() => document.querySelector('#configSaveBadge').dataset.state === 'saved');
        assert.equal((await config(context, bridge)).heroNameCorrection, true);
        assert.deepEqual(await allTerms(context, bridge), importedTerms);
        pass('First Full → Lite switch imports explicit false, both tones and personal glossary; with correction on, the saved personal term still wins');
        await page.close();
        return;
    }

    let tested = await preview(page, '蓝梦没大', 'outgoing', 'fast');
    assert.match(tested.result, /纠错后：岚梦没大/);
    assert.match(tested.result, /蓝梦 → 岚梦（Haze） · 中文同音/);
    assert.match(tested.data.prepared, /Haze/);
    assert.equal((await preview(page, 'Yamto')).data.corrections[0].english, 'Yamato');
    assert.equal((await preview(page, 'focus Yamto')).data.corrections.length, 0);
    await preview(page, '蓝梦没大', 'outgoing', 'fast');
    await checkGlossaryWidth(page, 'Lite');
    await capture(page, 'lite-preview.png');
    pass('Existing Lite profile missing the switch opens enabled and shows real correction and reason');

    const oldTerms = await allTerms(context, bridge);
    assert.deepEqual(oldTerms, stock);
    await addDraft(page, '微妲', '精简测试别名', 'Yamato');
    await saveTerms(page, context, bridge, '微妲', '精简测试别名');
    const saved = await allTerms(context, bridge);
    assert.deepEqual(saved.filter(term => term.source !== '微妲'), stock);
    tested = await preview(page, '微妲没大', 'outgoing');
    assert.equal(tested.data.corrections.length, 0);
    assert.match(tested.data.prepared, /Yamato/);
    await correction.uncheck();
    await page.locator('#saveLite').click();
    await page.waitForFunction(() => document.querySelector('#configSaveBadge').dataset.state === 'saved');
    assert.equal((await config(context, bridge)).heroNameCorrection, false);
    assert.equal((await previewWithoutOverride(context, bridge, '蓝梦没大')).corrections.length, 0);
    await page.close();
    const reopened = await openPage(context, bridge, 'lite');
    await openGlossary(reopened, 'lite');
    assert(!await reopened.getByRole('switch', {name: '角色名称智能纠错'}).isChecked());
    await preview(reopened, '微妲没大', 'outgoing', 'quality');
    await capture(reopened, 'lite-disabled-personal-term.png');
    await reopened.close();
    pass('Lite saves a personal alias with the real glossary API and reopens unchecked with the saved alias and stock entries');
}

async function checkStockHandshake(bridge, phase, context) {
    const {version, buildId} = bridge.health;
    const session = 'synthetic-' + phase;
    let serverId;
    for (const seq of [1, 2, 3]) {
        const response = await fetch(bridge.origin + '/game/' + bridge.pairing, {
            method: 'POST', headers: {'Content-Type':'application/json', Origin:bridge.origin},
            body: JSON.stringify({session, seq, serverId, clientVersion:version, clientBuildId:buildId,
                messages:[], poll:[], heroCorrectionRoster:['Abrams','Bebop','Dynamo','Graves','Billy','Apollo',
                    'Vindicta','Lash','Ivy','Grey Talon','McGinnis','Haze']}),
        });
        assert.equal(response.status, 200);
        const payload = await response.json();
        assert.equal(payload.buildId, buildId);
        assert.equal(payload.session, session);
        assert(!payload.capabilities.includes('hero-correction-roster-v1'));
        assert(payload.capabilities.includes('live-term-hints'));
        assert(!JSON.stringify(payload).includes('McGinnis'));
        serverId = payload.serverId;
        assert.ok(serverId);
    }
    pass(phase + ' stock /game handshake keeps unverified roster support disabled');
    const input = '蓝牛 铜皮铁骨 蓝牛 PRIVATE_DRAFT_123';
    let seq = 3;
    const draftSeq = 77;
    const testDraft = async extra => {
        const response = await fetch(bridge.origin + '/game/' + bridge.pairing, {
            method: 'POST', headers: {'Content-Type':'application/json', Origin:bridge.origin},
            body: JSON.stringify({session, seq:++seq, serverId, clientVersion:version, clientBuildId:buildId,
                messages:[], poll:[], chatOpen:true, draftText:input, draftSeq,...extra})
        });
        assert.equal(response.status, 200);
        const payload = await response.json();
        assert.deepEqual(payload.results, []);
        assert.deepEqual(payload.outgoing, []);
        assert(!JSON.stringify(payload).includes('PRIVATE_DRAFT_123'));
        return payload.draftHints;
    };
    const prior = await config(context, bridge);
    assert.equal((await api(context,bridge.origin,'config','PUT',{...prior,heroNameCorrection:true})).status,200);
    const personal = phase === 'lite-old' || phase === 'lite-reopen';
    const grouped = await testDraft({draftText:'微妲出法反和驱散'});
    assert.deepEqual(grouped.items.map(item=>item.en), [personal ? 'Yamato' : 'Vindicta','Counterspell','Dispel Magic']);
    assert(grouped.items.slice(1).every(item=>item.kind==='item' && item.icon));
    assert.deepEqual((await testDraft({draftText:'没办法反打'})).items,[]);
    pass(phase + ' live Chinese item aliases, icons and false-positive guard');
    const purchase = '微妲 出一个天谴圣物';
    for (let i=2; i<=purchase.length; i++) {
        const reply = await testDraft({draftText:purchase.slice(0,i)});
        assert.equal(reply.items[0]?.en,personal ? 'Yamato' : 'Vindicta');
        assert.equal(reply.items[0]?.matched,'微妲');
        assert.equal(reply.items[0]?.kind,'hero');
        if (i===purchase.length) {
            assert.deepEqual(reply.items.map(item=>item.en), [personal ? 'Yamato' : 'Vindicta','Cursed Relic']);
            assert.equal(reply.items[1].kind,'item');
            assert(reply.items.every(item=>item.icon));
        }
    }
    assert.equal((await api(context,bridge.origin,'config','PUT',{...prior,heroNameCorrection:false})).status,200);
    assert.deepEqual((await testDraft({draftText:purchase})).items.map(item=>item.en),personal ? ['Yamato','Cursed Relic'] : ['Cursed Relic']);
    assert.equal((await api(context,bridge.origin,'config','PUT',prior)).status,200);
    pass(phase + ' live purchase retains hero through every prefix and respects correction toggle');
    const cards = await testDraft({});
    assert.deepEqual(cards.items.map(x=>x.en), ['Abrams','Metal Skin']);
    assert.equal(cards.seq,draftSeq);
    assert.equal(cards.items[0].matched,'蓝牛');
    assert.equal(cards.items[0].kind,'hero');
    assert.equal(cards.items[1].kind,'item');
    assert.match(cards.items[0].icon,/heroes\/bull_sm/);
    const savedSettings=await config(context,bridge);
    assert.equal(cards.items[1].zh,savedSettings.chineseNameStyle==='legacy'?'金属皮肤':'铜皮铁骨');
    for (const change of [{enabled:false},{outgoingEnabled:false},{outgoingTermHints:false}]) {
        assert.equal((await api(context,bridge.origin,'config','PUT',{...savedSettings,...change})).status,200);
        assert.equal(await testDraft({}),null);
    }
    assert.equal((await api(context,bridge.origin,'config','PUT',{...savedSettings,outgoingTargetLanguage:'ja'})).status,200);
    assert.deepEqual(await testDraft({}), cards);
    assert.equal((await api(context,bridge.origin,'config','PUT',savedSettings)).status,200);
    assert.equal((await api(context,bridge.origin,'config','PUT',{...savedSettings,outgoingTermHintDisplay:'invalid'})).status,400);
    for(const patch of [{draftSeq:0},{draftSeq:-1},{chatOpen:false},{settingsOpen:true},{clientBuildId:'different'},{serverId:'old'},{draftText:'x'.repeat(1025)}]){
        assert.equal(await testDraft(patch), null);
    }
    // Exercise the fixed-address dispatcher over successive packets.
    const frame = await context.newPage();
    try {
        await frame.goto(bridge.origin+'/bridge/'+bridge.pairing);
        for (let cycle=0;cycle<2;cycle++) {
            const packet = { session, seq:++seq, serverId, clientVersion:version, clientBuildId:buildId, chatOpen:true, draftSeq, messages:[], poll:[] };
            await require('./helpers/bridge-wire.cjs').submit(frame,{...packet,draftText:input});
            await frame.waitForFunction(seq => document.title.startsWith('DLT:{') && JSON.parse(document.title.slice(4)).seq === seq,seq,{timeout:6000});
            const reply = JSON.parse((await frame.title()).slice(4));
            assert.deepEqual(reply.draftHints, cards);
            assert(!JSON.stringify(reply).includes('PRIVATE_DRAFT_123'));
        }
    } finally { await frame.close(); }
    pass(phase + ' real draft route and repeated HTML calls return bilingual cards without chat submission or draft echo');
}

async function main() {
    const fullRuntime = process.env.DLT_FULL_UI_RUNTIME;
    const liteRuntime = process.env.DLT_LITE_UI_RUNTIME;
    if (!fullRuntime) throw Error('Set DLT_FULL_UI_RUNTIME to the isolated Full Bridge build directory');
    if (!liteRuntime && !process.argv.includes('--full-only')) throw Error('Set DLT_LITE_UI_RUNTIME to the isolated Lite Bridge build directory');
    const full = stage('full', fullRuntime);
    const lite = liteRuntime ? stage('lite', liteRuntime) : null;
    // Let Windows release the copied test binaries before starting a new process.
    await delay(3500);
    const shared = path.join(stateRoot, 'shared');
    const oldLite = path.join(stateRoot, 'old-lite');
    fs.mkdirSync(shared);
    fs.mkdirSync(path.join(oldLite, 'lite'), {recursive: true});
    fs.writeFileSync(path.join(shared, 'settings.json'), JSON.stringify(oldSettings));
    fs.writeFileSync(path.join(oldLite, 'lite/settings.json'), JSON.stringify({...oldSettings, mode: 'fast', outgoingMode: 'fast'}));

    const browser = await chromium.launch({channel: 'msedge', headless: true, args: ['--disable-background-networking']});
    const context = await browser.newContext({viewport: {width: 1440, height: 900}, serviceWorkers: 'block'});
    await context.route('**/*', route => {
        const {hostname, pathname} = new URL(route.request().url());
        if (hostname !== 'localhost' || /^\/api\/(test|deepseek\/refresh|updates\/check)$/.test(pathname)) {
            blockedRequests.push(`${hostname}${pathname}`);
            return route.abort('blockedbyclient');
        }
        return route.continue();
    });
    const withBridge = async (runtime, state, phase, run) => {
        const bridge = await start(runtime, state, phase);
        try { await run(bridge); await checkStockHandshake(bridge, phase, context); }
        finally { await bridge.stop(context); }
    };
    try {
        await withBridge(full, shared, 'full', bridge => fullRegression(context, bridge));
        if (lite) {
            await withBridge(lite, shared, 'lite-import', bridge => liteRegression(context, bridge, true));
            await withBridge(lite, oldLite, 'lite-old', bridge => liteRegression(context, bridge, false));
            await withBridge(lite, oldLite, 'lite-reopen', async bridge => {
                const page = await openPage(context, bridge, 'lite');
                await openGlossary(page, 'lite');
                assert(!await page.getByRole('switch', {name: '角色名称智能纠错'}).isChecked());
                assert.equal((await previewWithoutOverride(context, bridge, '蓝梦没大')).corrections.length, 0);
                await page.close();
                pass('Lite process restart reads explicit false from its own settings file');
            });
        }
        await withBridge(full, shared, 'full-reopen', async bridge => {
            const page = await openPage(context, bridge, 'full');
            await openGlossary(page, 'full');
            assert(!await page.getByRole('switch', {name: '角色名称智能纠错'}).isChecked());
            assert.equal((await previewWithoutOverride(context, bridge, '蓝梦没大')).corrections.length, 0);
            await page.close();
            pass(lite ? 'Switching back to Full reads its previously saved false' : 'Full process restart reads explicit false from disk');
        });
        for (const folder of [shared, oldLite]) {
            for(const rel of fs.readdirSync(folder,{recursive:true})) {
                const filename=path.join(folder,rel);
                if (fs.statSync(filename).isFile()) assert(!fs.readFileSync(filename).includes('PRIVATE_DRAFT_123'));
            }
        }
        assert.deepEqual(pageErrors, []);
        assert.deepEqual(blockedRequests, []);
        pass('No browser exceptions and no attempted external or translation-provider test requests');
    } finally {
        await browser.close();
        fs.writeFileSync(path.join(task, lite ? 'hero-correction-ui-result.json' : 'hero-correction-full-result.json'), JSON.stringify({
            passed: checks.length, checks, pageErrors, blockedRequests, state: stateRoot, fullRuntime, liteRuntime,
        }, null, 2));
    }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
