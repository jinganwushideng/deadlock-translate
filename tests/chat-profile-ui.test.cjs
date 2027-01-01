// Offline. Exercise the actual compiled settings pages, including persistence.
const {chromium} = require('playwright');
const assert = require('node:assert/strict');
const path = require('node:path');
const fs = require('node:fs');
const web = path.resolve(__dirname, '../src/Bridge/wwwroot');
const origin = 'http://127.0.0.1:18676';
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

async function exercise(browser, lite) {
    const context = await browser.newContext({viewport: {width: 1120, height: 780}});
    const page = await context.newPage();
    page.setDefaultTimeout(6000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    let saves = 0, probes = 0, available = false;
    const defaults = {
        mode: lite ? 'fast' : 'hybrid', outgoingMode: lite ? 'fast' : 'auto', buildTextMode: 'fast',
        fastProvider: 'azure', outgoingFallbackFast: true, incomingScope: 'all_players',
        model: 'deepseek-flash', llmBaseUrl: 'https://api.deepseek.com/v1', llmThinkingEnabled: true,
        llmIndependentProfiles: true, incomingThinking: true, outgoingThinking: true,
        outgoingHotkey: 'LAlt+Space', enabled: true, outgoingEnabled: true, outgoingTargetLanguage: 'en',
        incomingTargetLanguage: 'zh-Hans', outgoingDisplayMode: 'translation'
    };
    let settings = {...defaults};
    await page.route('**/*', route => {
        const request = route.request(), {origin: target, pathname} = new URL(request.url());
        if (target !== origin) return route.abort();
        if (request.isNavigationRequest())
            return route.fulfill({path: path.join(web, lite ? 'lite.html' : 'index.html')});
        if (pathname === '/app.js' && lite) return route.fulfill({path: process.env.DLT_UPDATE_TEST_LITE_JS});
        if (pathname === '/api/config') {
            if (request.method() === 'PUT') {
                saves++;
                settings = request.postDataJSON();
            }
            return route.fulfill({json: {settings, revision: 'test-'+saves, hasLlmKey:true, hasAzureKey:true}});
        }
        if (pathname === '/api/codex/status') {
            assert.equal(request.method(), 'GET');
            probes++;
            return route.fulfill({json: {available}});
        }
        if (pathname === '/api/terms') return route.fulfill({json: [], headers: {ETag:'"terms"'}});
        if (pathname === '/api/languages') return route.fulfill({json: [
            {id: 'zh-Hans', name: '简体中文'}, {id: 'en', name: '英语'}, {id: 'ja', name: '日语'}
        ]});
        if (pathname === '/api/outgoing') return route.fulfill({json: {items: []}});
        if (pathname === '/api/status') return route.fulfill({json: {
            engine: {connected:false, messages:0, pending:0},
            diagnostics: {phase:'waiting-for-game', certificate:{state:'ready'}, gamePrivileges:{detected:false}}
        }});
        if (pathname === '/api/voice') return route.fulfill({status:503, json:{}});
        if (pathname.startsWith('/api/')) return route.fulfill({json:{}});
        const file = path.join(web, path.basename(pathname));
        return fs.existsSync(file) ? route.fulfill({path:file}) : route.fulfill({status:404});
    });
    async function open() {
        await page.goto(origin + '/in-game/test');
        await page.waitForFunction(() => document.querySelector('#connection').textContent === '后台已连接');
        await page.locator(lite ? '[data-lite-page="outgoing"]' : '[data-page="shortcuts"]').click();
    }
    async function saved(test) {
        for (let i=0; i<100; i++) {
            if (test()) return;
            await delay(70);
        }
        throw Error('Draft did not save. '+ await page.locator('#notice').innerText()+' '+errors.join(','));
    }
    const click = id => page.locator('#'+id).click();
    try {
        await open();
        await delay(700);
        assert.equal(saves,0);
        assert.equal(probes,0);
        await click('chatCodexPreset');
        await saved(() => settings.codexHotkey === 'LAlt+Space' && settings.codexEnabled);
        assert.equal(settings.outgoingHotkey, defaults.outgoingHotkey);
        assert.equal(settings.modelOnly, false);
        for (const key of ['mode','outgoingMode','buildTextMode','fastProvider','outgoingFallbackFast',
            'llmThinkingEnabled','incomingThinking','outgoingThinking','llmBaseUrl','model']) {
            assert.equal(settings[key], defaults[key], key);
        }
        assert.ok(!settings.llmKey && !settings.azureKey);
        if (!lite) await page.locator('[data-page="providers"]').click();
        await click('checkCodex');
        await page.locator('#codexStatus').filter({hasText:'未找到'}).waitFor();
        available = true;
        await click('checkCodex');
        await page.locator('#codexStatus').filter({hasText:'已找到'}).waitFor();
        assert.equal(probes,2);
        await page.locator('#codexModel').fill('example/test-v1');
        await page.locator('#codexModel').blur();
        await saved(() => settings.codexModel==='example/test-v1');
        await open();
        assert.equal(await page.locator('#codexModel').inputValue(),'example/test-v1');
        assert.equal(await page.locator('#codexHotkey').inputValue(), 'LAlt+Space');
        if (!lite) {
            await page.locator('[data-page="providers"]').click();
            assert.ok(await page.locator('#modelOnly').isVisible());
            assert.ok(await page.locator('#codexEnabled').isChecked());
            await page.locator('[data-page="shortcuts"]').click();
        } else assert.ok(await page.locator('#codexEnabled').isVisible());
        await click('chatStandardPreset');
        await saved(() => settings.outgoingHotkey === 'LAlt+Space' && !settings.codexEnabled);
        assert.ok(!settings.codexEnabled);
        assert.equal(settings.outgoingMode,defaults.outgoingMode);
        assert.equal(settings.mode,defaults.mode);
        if (!lite) {
            await page.locator('[data-page="providers"]').click();
            await page.locator('#fastProvider').selectOption('bing');
        }
        assert.ok((await page.locator('#freeChatState').innerText()).includes('HTTP 401/403'));
        await page.locator('#myMemoryChat').check();
        let probeReply = {status:401, json:{error:'unauthorized'}};
        const routeProbe = route => route.fulfill(probeReply);
        await page.route('**/api/test', routeProbe);
        try {
            await click('testMyMemory');
            await page.locator('#freeChatResult').filter({hasText:'设置会话已失效'}).waitFor();
            probeReply = {status:502, json:{error:'MyMemory 免费额度已用完或请求受限'}};
            await click('testMyMemory');
            await page.locator('#freeChatResult').filter({hasText:'MyMemory 免费额度已用完'}).waitFor();
        } finally { await page.unroute('**/api/test', routeProbe); }
        await page.locator('#myMemoryChat').uncheck();
        assert.ok((await page.locator('#freeChatState').innerText()).includes('HTTP 401/403'));
        assert.deepEqual(errors,[]);
        console.log('PASS',lite?'Lite':'Full','profile presets, explicit probe, free-chat 401/403 hints, save/reload and original engine settings');
    } finally { await context.close(); }
}

(async () => {
    assert.ok(process.env.DLT_UPDATE_TEST_LITE_JS, 'Set DLT_UPDATE_TEST_LITE_JS to compiled Lite app.js');
    const browser = await chromium.launch({channel:'msedge',headless:true});
    try { for(const lite of [false,true]) await exercise(browser,lite); }
    finally { await browser.close(); }
})().catch(e => {console.error(e); process.exitCode=1;});
