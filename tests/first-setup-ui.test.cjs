const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {randomBytes} = require('node:crypto');
const fs = require('node:fs/promises');
const net = require('node:net');
const os = require('node:os');
const path = require('node:path');
const {setTimeout: delay} = require('node:timers/promises');
const {chromium} = require('playwright');
const versions = require('../version.json');

const screenshotDir = process.env.DLT_SETUP_SCREENSHOTS;
const privateSample = 'fixture-only-api-key-8238';
const card = '.dlt-tour-card';

async function freePort() {
    const server = net.createServer();
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const port = server.address().port;
    await new Promise(resolve => server.close(resolve));
    return port;
}

async function withEdition(browser, edition, engine, run) {
    const lite = edition === 'lite';
    const runtime = lite
        ? process.env.DLT_TEST_LITE_RUNTIME || path.resolve(__dirname, '../dist/DeadlockTranslate-Lite-' + versions.liteVersion)
        : process.env.DLT_TEST_FULL_RUNTIME || path.resolve(__dirname, '../dist/DeadlockTranslate-' + versions.version);
    const exe = path.join(runtime, 'DeadlockTranslate.exe');
    await fs.access(exe);
    const state = await fs.mkdtemp(path.join(os.tmpdir(), 'dlt-web-tour-'));
    const profile = lite ? path.join(state, 'lite') : state;
    const pairing = randomBytes(24).toString('hex');
    const pairingFile = path.join(state, 'pairing.key');
    await fs.mkdir(profile, {recursive: true});
    const config = {
        mode: engine === 'api' ? 'quality' : 'fast',
        outgoingMode: engine === 'api' && !lite ? 'quality' : 'fast',
        fastProvider: engine === 'azure' ? 'azure' : 'bing',
        llmPreset: 'custom', llmBaseUrl: 'https://fixture.invalid/v1', model: 'fixture-model',
        outgoingHotkey: 'F8', enabled: true, outgoingEnabled: true, llmKeepAliveEnabled: false,
        incomingScope: 'all_players', incomingTargetLanguage: 'zh-Hans', outgoingTargetLanguage: 'en'
    };
    const configFile = path.join(profile, 'settings.json');
    const original = JSON.stringify(config);
    await fs.writeFile(configFile, original);
    await fs.writeFile(pairingFile, pairing);
    const port = await freePort();
    let httpsPort;
    do { httpsPort = await freePort(); } while (httpsPort === port);
    const base = 'http://localhost:' + port;
    const child = spawn(exe, [
        '--no-shell', '--no-hotkey', '--data-dir', state, '--pairing-file', pairingFile,
        '--port', String(port), '--https-port', String(httpsPort)
    ], {cwd: runtime, windowsHide: true, stdio: 'ignore'});
    const exit = new Promise(resolve => {
        child.once('exit', resolve);
        child.once('error', resolve);
    });
    let context;
    try {
        for (let i = 0;; i++) {
            try { if ((await fetch(base + '/health')).ok) break; } catch {}
            assert(i < 120 && child.exitCode === null, edition + ' backend did not start');
            await delay(100);
        }
        const entry = await (await fetch(base + '/control/' + pairing + '/session', {method: 'POST'})).json();
        context = await browser.newContext({viewport: {width: 1440, height: 840}, ignoreHTTPSErrors: true});
        const page = await context.newPage();
        const errors = [], requests = [], external = [];
        page.on('pageerror', error => errors.push(error.message));
        await context.route('**/*', route => {
            const request = route.request();
            const url = new URL(request.url());
            if (url.hostname !== 'localhost' || ![String(port), String(httpsPort)].includes(url.port)) {
                external.push(url.origin);
                return route.abort();
            }
            if (url.pathname.startsWith('/api/')) requests.push([request.method(), url.pathname]);
            return route.continue();
        });

        const fixture = {base, game: `https://localhost:${httpsPort}/in-game/${pairing}`,
            guide: base + '/#first-setup', normal: entry.url, requests,
            unchanged: async () => {
                assert.equal(await fs.readFile(configFile, 'utf8'), original);
                assert(!requests.some(([method]) => method !== 'GET'), 'the guide must not write or run tests');
            }};
        await run(page, fixture);
        assert.deepEqual(errors, []);
        assert.deepEqual(external, []);
        assert(!requests.some(([, route]) => /^\/api\/(test|providers\/.*test|.*keep-alive|deepseek\/balance)/.test(route)),
            'the guide must not perform translation tests or provider calls');
    } finally {
        await context?.close();
        if (child.exitCode === null) child.kill();
        await exit;
        await fs.rm(state, {recursive: true, force: true, maxRetries: 5, retryDelay: 150});
    }
}

async function capture(page, name) {
    if (screenshotDir) await page.screenshot({path: path.join(screenshotDir, name + '.png'), animations: 'disabled'});
}

const categories = {
    full: [
        ['overview', '概览'], ['incoming', '接收翻译'], ['outgoing', '发送翻译'],
        ['buildText', '出装翻译'], ['shortcuts', '快捷键与短语'], ['providers', '翻译服务'],
        ['glossary', '游戏词库'], ['appearance', '显示样式'], ['performance', '性能与队列'],
        ['diagnostics', '诊断与日志']
    ],
    lite: [
        ['incoming', '接收翻译'], ['outgoing', '发送翻译'], ['glossary', '游戏词库'], ['author', '作者信息']
    ]
};
const categorySelector = 'nav :is(button[data-page], button[data-lite-page])';
const targetSelector = 'nav [data-dlt-tour-target]';

async function show(page, edition, index) {
    const [category, title] = categories[edition][index];
    const total = categories[edition].length;
    await page.locator(card).waitFor();
    await page.waitForFunction(([heading, count]) =>
        document.querySelector('#dlt-tour-title')?.textContent === heading &&
        document.querySelector('.dlt-tour-count')?.textContent === count, [title, (index + 1) + ' / ' + total]);
    await page.waitForFunction(({category, targetSelector, card}) => {
        const target = document.querySelector(targetSelector);
        if ((target?.dataset.page ?? target?.dataset.litePage) !== category || !target.classList.contains('active')) return false;
        const nav = target.closest('nav');
        const button = target.getBoundingClientRect();
        const rail = nav.getBoundingClientRect();
        const panel = document.querySelector(card).getBoundingClientRect();
        const marker = document.querySelector('.dlt-tour-marker');
        const mark = marker.getBoundingClientRect();
        const center = document.elementFromPoint(button.left + button.width / 2, button.top + button.height / 2);
        const anchored = innerWidth > 800 ? Math.abs(panel.left - mark.right - 18) <= 1 : panel.top >= rail.bottom;
        return button.width > 0 && button.height > 0 &&
            button.top >= rail.top - 1 && button.bottom <= rail.top + nav.clientHeight + 1 &&
            button.left >= rail.left - 1 && button.right <= rail.left + nav.clientWidth + 1 &&
            panel.top >= 0 && panel.bottom <= innerHeight + 1 && panel.right <= innerWidth + 1 && panel.left >= 0 &&
            anchored && (panel.bottom <= button.top || panel.top >= button.bottom || panel.left >= button.right || panel.right <= button.left) &&
            !marker.hidden && mark.top <= button.top + 1 && mark.bottom >= button.bottom - 1 &&
            mark.left <= button.left + 1 && mark.right >= button.right - 1 &&
            (center === target || target.contains(center));
    }, {category, targetSelector, card}, {timeout: 7000}).catch(async error => {
        const details = await page.evaluate(({targetSelector, card}) => {
            const rail = document.querySelector('nav');
            return {
                target: document.querySelector(targetSelector)?.getBoundingClientRect().toJSON(),
                panel: document.querySelector(card)?.getBoundingClientRect().toJSON(),
                nav: rail?.getBoundingClientRect().toJSON(),
                navScroll: [rail?.scrollLeft, rail?.scrollTop],
                navClient: [rail?.clientWidth, rail?.clientHeight],
                viewport: [innerWidth, innerHeight]
            };
        }, {targetSelector, card});
        await capture(page, 'failure-' + edition + '-' + category);
        throw new Error('Bad guide geometry for ' + edition + ' / ' + category + ': ' + JSON.stringify(details), {cause: error});
    });
    assert.equal(await page.locator(targetSelector).count(), 1);
    assert.equal(await page.locator(card + ' .dlt-tour-progress .is-reached').count(), index + 1);
    assert.equal(await page.locator('#pageTitle').textContent(), title);
    assert.equal(await page.locator('#pageTitle').evaluate(heading => getComputedStyle(heading).color), 'rgb(157, 244, 178)');
    assert(await page.locator('#' + category).isVisible());
    assert.equal(await page.locator('nav [data-section].current').count(), 0);
    assert.equal(await page.locator('main .dlt-tour-card, main [data-dlt-tour-target], .dlt-tour-spot').count(), 0);
    assert.equal(await page.locator('main .page:visible .is-current-group').count(), 0);
    const detail = await page.locator(card + ' .dlt-tour-detail').textContent();
    assert(detail);
    if (edition === 'full' && category === 'incoming') assert.match(detail, /队友语音翻译.*本地模型或语音 API.*自动使用兼容采集/);
    if (edition === 'full' && category === 'outgoing') assert.match(detail, /语音输入.*快捷键.*麦克风/);
    if (edition === 'lite') assert.doesNotMatch(detail, /兼容采集|队友语音翻译|语音输入/);
    assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth));
}

const advance = page => page.locator(card + ' .dlt-tour-next').click();
const back = page => page.locator(card + ' .dlt-tour-back').click();
const gone = page => page.locator(card).waitFor({state: 'detached'});

async function ordinary(page, fixture) {
    await page.goto(fixture.normal);
    await page.waitForFunction(() => document.querySelector('#incomingTargetLanguage')?.value === 'zh-Hans');
    await gone(page);
    assert.equal(page.url(), fixture.base + '/');
    assert.equal(await page.locator('#pageTitle').evaluate(heading => getComputedStyle(heading).color), 'rgb(157, 244, 178)');
}

async function settingsAppearance(page) {
    return page.evaluate(() => [
        '.shell', '.shell > aside', '.shell .brand', 'nav', 'nav .active', '.shell main',
        'main header', '#pageTitle', '#contentScroll', '.header-status button:not([hidden])'
    ].map(selector => {
        const node = document.querySelector(selector);
        const box = node.getBoundingClientRect();
        const style = getComputedStyle(node);
        return {
            selector,
            box: [box.x, box.y, box.width, box.height],
            font: style.font,
            color: style.color,
            textShadow: style.textShadow,
            background: style.background,
            padding: style.padding
        };
    }));
}

async function start(page, fixture, edition) {
    await ordinary(page, fixture);
    const baseline = await settingsAppearance(page);
    if (edition === 'full') assert.equal(await page.locator('#subnav-overview .current').textContent(), '本次运行');
    const actual = await page.locator(categorySelector).evaluateAll(entries => entries
        .filter(entry => entry.getClientRects().length)
        .map(entry => [entry.dataset.page ?? entry.dataset.litePage, entry.textContent.trim()]));
    assert.deepEqual(actual, categories[edition]);

    await page.goto('about:blank');
    const configRequest = page.waitForRequest(request => request.url() === fixture.base + '/api/config');
    let release;
    const blocked = new Promise(resolve => { release = resolve; });
    const config = fixture.base + '/api/config';
    const gate = async route => {
        await blocked;
        await route.fallback();
    };
    await page.route(config, gate);
    try {
        await page.goto(fixture.guide);
        await configRequest;
        assert.equal(page.url(), fixture.base + '/');
        await gone(page);
    } finally {
        release();
    }
    await show(page, edition, 0);
    const guided = await settingsAppearance(page);
    assert.deepEqual(guided, baseline, 'guide leaves the settings surface geometry and styles intact');
    if (screenshotDir) {
        const {width, height} = page.viewportSize();
        const name = edition + '-settings-layout-' + width + 'x' + height + '.json';
        await fs.writeFile(path.join(screenshotDir, name), JSON.stringify({ordinary: baseline, guided}, null, 2) + '\n');
    }
    await page.unroute(config, gate);
    assert(await page.locator(card + ' .dlt-tour-back').isDisabled());
}

async function walk(page, edition, onStep = async () => {}) {
    const total = categories[edition].length;
    for (let index = 0; index < total; index++) {
        await show(page, edition, index);
        await onStep(index);
        if (index < total - 1) await advance(page);
    }
    assert.equal(await page.locator(card + ' .dlt-tour-next').textContent(), '完成');
}

async function manual(page, edition, index) {
    const [category] = categories[edition][index];
    await page.locator(edition === 'lite' ? '[data-lite-page="' + category + '"]' : '[data-page="' + category + '"]').click();
    await show(page, edition, index);
}

async function run() {
    if (screenshotDir) await fs.mkdir(screenshotDir, {recursive: true});
    const browser = await chromium.launch({channel: 'msedge', headless: true});
    try {
        await withEdition(browser, 'full', 'free', async (page, fixture) => {
            await start(page, fixture, 'full');
            await capture(page, '01-full-overview-1440x840');
            await advance(page);
            await page.setViewportSize({width: 900, height: 630});
            await show(page, 'full', 1);
            const intersectsBeforeFocus = await page.evaluate(() => {
                const editor = document.getElementById('incomingTargetLanguage');
                const content = document.getElementById('contentScroll');
                const panel = document.querySelector('.dlt-tour-card').getBoundingClientRect();
                content.scrollTop += editor.getBoundingClientRect().top - panel.top - 22;
                const box = editor.getBoundingClientRect();
                editor.focus({preventScroll: true});
                return box.right > panel.left && box.left < panel.right && box.bottom > panel.top && box.top < panel.bottom;
            });
            assert(intersectsBeforeFocus, 'exercise a settings control within the original guide card footprint');
            await page.waitForFunction(() => {
                const editor = document.activeElement.getBoundingClientRect();
                const panel = document.querySelector('.dlt-tour-card').getBoundingClientRect();
                return document.activeElement.id === 'incomingTargetLanguage' &&
                    (editor.right <= panel.left || editor.left >= panel.right ||
                        editor.bottom <= panel.top || editor.top >= panel.bottom);
            });
            await capture(page, '09-full-focus-clearance-900x630');
            await page.setViewportSize({width: 1440, height: 840});
            await back(page);
            await show(page, 'full', 0);
            await walk(page, 'full', async index => {
                if (index === 5) await capture(page, '02-full-providers-1440x840');
            });
            await capture(page, '03-full-diagnostics-1440x840');
            await advance(page);
            await gone(page);
            assert(await page.locator('#diagnostics').isVisible());
            await page.reload();
            await gone(page);
            await fixture.unchanged();
        });

        await withEdition(browser, 'full', 'api', async (page, fixture) => {
            await page.setViewportSize({width: 390, height: 650});
            await page.emulateMedia({reducedMotion: 'reduce'});
            await start(page, fixture, 'full');
            await manual(page, 'full', 1);
            const section = page.locator('#subnav-incoming [data-section="teammateVoiceCard"]');
            await section.click();
            await section.waitFor();
            await page.waitForFunction(() => document.querySelector('#subnav-incoming .current')?.dataset.section === 'teammateVoiceCard');
            assert.equal(await page.locator('#dlt-tour-title').textContent(), '接收翻译');

            await manual(page, 'full', 9);
            assert(await page.locator('nav').evaluate(node => node.scrollLeft > 0));
            await capture(page, '04-full-diagnostics-390x650');
            await back(page);
            await show(page, 'full', 8);
            const scroller = page.locator('#contentScroll');
            await scroller.hover();
            await page.mouse.wheel(0, 390);
            await page.waitForFunction(() => document.getElementById('contentScroll').scrollTop > 0);
            assert(await page.locator(card).isVisible());
            await page.locator(card + ' .dlt-tour-next').focus();
            await page.keyboard.press('Escape');
            await gone(page);
            await fixture.unchanged();
        });

        await withEdition(browser, 'full', 'azure', async (page, fixture) => {
            await page.setViewportSize({width: 1024, height: 460});
            await start(page, fixture, 'full');
            await walk(page, 'full');
            assert(await page.locator('nav').evaluate(node => node.scrollTop > 0));
            await capture(page, '05-full-diagnostics-1024x460');
            await page.locator(card + ' .dlt-tour-skip').click();
            await gone(page);
            await page.reload();
            await gone(page);
            await fixture.unchanged();
        });

        await withEdition(browser, 'lite', 'free', async (page, fixture) => {
            await start(page, fixture, 'lite');
            await capture(page, '06-lite-incoming-1440x840');
            await walk(page, 'lite');
            await capture(page, '07-lite-author-1440x840');
            await page.setViewportSize({width: 320, height: 430});
            await show(page, 'lite', 3);
            await capture(page, '08-lite-author-320x430');
            await page.locator(card + ' .dlt-tour-close').click();
            await gone(page);
            await fixture.unchanged();
            await page.goto(fixture.game + '?windowLoad=1#first-setup');
            await page.waitForFunction(() => document.title.startsWith('DLTSETTINGS:ready:'));
            await gone(page);
        });

        await withEdition(browser, 'lite', 'api', async (page, fixture) => {
            await page.setViewportSize({width: 320, height: 430});
            await start(page, fixture, 'lite');
            await page.setViewportSize({width: 1440, height: 840});
            await show(page, 'lite', 0);
            await manual(page, 'lite', 3);
            await manual(page, 'lite', 0);
            assert.equal(await page.locator('#llmKey').getAttribute('type'), 'password');
            assert(await page.locator('#llmKey').isVisible());
            await fixture.unchanged();

            // Editing through the ordinary settings page still works while the guide is open.
            await page.locator('#llmKey').fill(privateSample);
            assert(!(await page.locator(card).innerHTML()).includes(privateSample));
            await page.keyboard.press('Escape');
            assert(await page.locator(card).isVisible(), 'the editor gets its own Escape');
            assert.equal(await page.locator('#llmKey').inputValue(), privateSample);

            const saved = page.waitForResponse(response => response.url() === fixture.base + '/api/config' &&
                response.request().method() === 'PUT' && response.ok());
            await page.locator(card + ' .dlt-tour-close').click();
            await saved;
            await gone(page);
            await page.reload();
            await gone(page);
            assert((await (await page.request.get(fixture.base + '/api/config')).json()).hasLlmKey);
            assert.equal(await page.locator('#llmKey').inputValue(), '');
        });
        console.log('Microsoft Edge passed the Full 10-category and Lite 4-category navigation guides.');
    } finally {
        await browser.close();
    }
}

run().catch(error => {
    console.error(error);
    process.exitCode = 1;
});

