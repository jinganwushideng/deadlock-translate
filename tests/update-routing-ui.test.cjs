const fs = require('node:fs');
const path = require('node:path');
const Module = require('node:module');
const assert = require('node:assert/strict');
const {chromium} = require('playwright');

const fixture = path.join(__dirname, 'native-editor-ui.test.cjs');
const loaded = new Module(fixture, module);
loaded.filename = fixture;
loaded.paths = module.paths;
loaded._compile(fs.readFileSync(fixture, 'utf8').split('(async()=>{')[0] + '\nmodule.exports={server};', fixture);
const {server} = loaded.exports;
const webRoot = path.resolve(__dirname, '../src/Bridge/wwwroot');

async function exercise(browser, edition, base) {
    const lite = edition === 'lite';
    const context = await browser.newContext({viewport: {width: 1280, height: 850}});
    const page = await context.newPage();
    const errors = [], calls = [];
    const status = {
        currentVersion: lite ? '0.1.5' : '0.7.9',
        available: false, size: 0, checkError: '在线版本暂无法确认。',
        download: 'idle', downloaded: 0, automatic: false, exitReminderEnabled: false
    };
    const nextVersion = lite ? '0.1.5.1' : '0.7.9.1';
    let startDownload;
    page.on('pageerror', error => errors.push(error.message));
    await page.route('**/*', route => {
        const url = new URL(route.request().url());
        if (url.origin !== base) return route.abort();
        if (route.request().isNavigationRequest()) {
            return route.fulfill({path: path.join(webRoot, lite ? 'lite.html' : 'index.html')});
        }
        if (url.pathname === '/app.js') {
            const compiled = process.env[lite ? 'DLT_UPDATE_TEST_LITE_JS' : 'DLT_UPDATE_TEST_FULL_JS'];
            if (compiled) return route.fulfill({path: compiled});
            if (lite) {
                const runtime = process.env.DLT_TEST_LITE_RUNTIME || path.resolve(__dirname, '../dist/DeadlockTranslate-Lite-' + require('../version.json').liteVersion);
                return route.fulfill({path: path.join(runtime, 'wwwroot', 'app.js')});
            }
        }
        if (url.pathname === '/api/languages') return route.fulfill({json: [{id: 'zh-Hans', name: '简体中文'}]});
        const asset = path.join(webRoot, path.basename(url.pathname));
        if (!url.pathname.startsWith('/api/') && fs.existsSync(asset)) return route.fulfill({path: asset});
        return route.continue();
    });
    await page.route(/\/api\/updates(?:\/[^?]*)?$/, async route => {
        const destination = new URL(route.request().url()).pathname.slice('/api/updates'.length);
        if (destination) calls.push(destination);
        if (destination.startsWith('/open/')) return route.fulfill({json: {opened: true}});
        if (destination === '/download') {
            await startDownload;
            Object.assign(status, {available: true, version: nextVersion, releaseSource: 'both', size: 8388608,
                checkError: null, downloadError: null, download: 'downloading', downloadSource: 'cnb', downloaded: 1048576});
        }
        if (destination === '/install') return route.fulfill({json: {opened: true}});
        if (destination === '/cancel') {
            if (status.queue) status.queue = {state: 'cancelled'};
            Object.assign(status, {download: 'cancelled', downloadError: '下载已取消。'});
        }
        if (destination === '/exit-reminder') status.exitReminderEnabled = route.request().postDataJSON().enabled;
        if (destination === '/automatic') status.automatic = route.request().postDataJSON().enabled;
        if (destination === '/queue') {
            assert.deepEqual(route.request().postDataJSON(), {version: nextVersion}, 'consent is bound to the displayed version');
            status.queue = {state: 'waiting', version: nextVersion};
        }
        return route.fulfill({json: status});
    });

    async function open(inGame = false) {
        await page.goto(base + (inGame ? '/in-game/fixture?inGame=1' : '/'));
        await page.waitForFunction(() => document.querySelector('#connection').textContent === '后台已连接');
        await page.locator(lite ? '[data-lite-page="author"]' : '[data-page="diagnostics"]').click();
    }
    const waitForText = (selector, value) => page.waitForFunction(([selector, value]) =>
        document.querySelector(selector).textContent.includes(value), [selector, value]);
    const download = page.locator(lite ? '#openUpdate' : '#releaseDownload');
    const cancel = page.locator(lite ? '#cancelLiteUpdate' : '#releaseCancel');
    const install = page.locator(lite ? '#installLiteUpdate' : '#releaseInstall');
    const reminder = page.locator(lite ? '#liteExitReminder' : '#releaseExitReminder');
    const automatic = lite ? '#liteAutomaticUpdate' : '#releaseAutomatic';
    const errorSelector = lite ? '#liteUpdateError' : '#releaseError';
    try {
        await open();
        await reminder.waitFor();
        if (!lite) await waitForText('#releaseState', status.currentVersion);
        assert(!await page.locator(automatic).isChecked(), 'automatic checking can also be re-enabled from both editions');
        await page.locator(automatic).check();
        await page.waitForFunction(id => !document.querySelector(id).disabled, automatic);
        assert.equal(calls.at(-1), '/automatic');
        assert(status.automatic);
        assert(!await reminder.isChecked(), 'a disabled exit reminder is reflected in settings');
        await reminder.check();
        await page.waitForFunction(id => !document.querySelector(id).disabled, lite ? '#liteExitReminder' : '#releaseExitReminder');
        assert.equal(calls.at(-1), '/exit-reminder');
        assert(status.exitReminderEnabled, 'both editions can restore the exit reminder');

        assert(await download.isVisible(), 'download remains available with no online metadata');
        let resolveStart;
        startDownload = new Promise(resolve => { resolveStart = resolve; });
        await download.click();
        assert(await download.isDisabled());
        await waitForText('#releaseState', '正在检查更新并选择下载源');
        resolveStart();
        await waitForText('#releaseState', 'CNB · 1.0 / 8.0 MB');
        Object.assign(status, {downloadKind: 'delta', transferSize: 2097152});
        await waitForText('#releaseState', '增补包并还原安装器 · CNB · 1.0 / 2.0 MB');
        Object.assign(status, {downloadKind: 'fallback', transferSize: status.size});
        await waitForText('#releaseState', '已切换到完整安装包 · CNB · 1.0 / 8.0 MB');
        assert.equal(calls.at(-1), '/download');
        assert(!await install.isVisible(), 'an in-progress download cannot launch the installer');
        await cancel.click();
        await waitForText(errorSelector, '下载已取消');
        assert.equal(calls.at(-1), '/cancel');

        await download.click();
        await waitForText('#releaseState', 'CNB · 1.0 / 8.0 MB');
        Object.assign(status, {download: 'failed', downloadError: '两个下载源均不可用，请手动打开夸克或百度网盘。'});
        await waitForText(errorSelector, '两个下载源均不可用');
        for (const [suffix, source] of [['Quark', 'quark'], ['Baidu', 'baidu'], ['Cnb', 'cnb']]) {
            const link = page.locator('#' + (lite ? 'liteUpdate' : 'releaseOpen') + suffix);
            await link.click();
            await waitForText(lite ? '#liteUpdateLinkStatus' : '#releaseLinkStatus', '已在系统浏览器打开');
            assert.equal(calls.at(-1), '/open/' + source);
        }
        if (lite) assert.equal(await page.getByText('旧完整版网盘（备用）').count(), 0);
        else {
            await page.getByText('旧完整版网盘（备用）', {exact: true}).click();
            await page.locator('#releaseOpenLegacyBaidu').click();
            await waitForText('#releaseLinkStatus', '已在系统浏览器打开');
            assert.equal(calls.at(-1), '/open/legacy-baidu');
        }

        await download.click();
        await waitForText('#releaseState', 'CNB · 1.0 / 8.0 MB');
        Object.assign(status, {download: 'ready', downloadKind: 'delta', downloaded: 2097152, transferSize: 2097152});
        await waitForText('#releaseState', '已用增补包还原并校验完整安装器');
        await install.waitFor();
        const screenshots = process.env.DLT_UPDATE_TEST_SCREENSHOTS;
        if (screenshots) {
            fs.mkdirSync(screenshots, {recursive: true});
            await page.locator(lite ? '#liteReleaseCard' : '#releaseUpdateCard').screenshot({path: path.join(screenshots, edition + '-web-update.png'), animations: 'disabled'});
        }
        assert(!calls.includes('/install'), 'finishing a download does not open the installer');
        page.once('dialog', dialog => dialog.dismiss());
        await install.click();
        assert(!calls.includes('/install'), 'declining the prompt does not open the installer');
        page.once('dialog', dialog => dialog.accept());
        const launched = page.waitForResponse(response => new URL(response.url()).pathname === '/api/updates/install');
        await install.click();
        assert((await launched).ok());

        Object.assign(status, {download: 'idle', downloadKind: undefined, transferSize: 0, downloaded: 0});
        await open(true);
        await waitForText(lite ? '#liteUpdateHelp' : '#releaseDownloadHelp', '在后台自动安装');
        await waitForText('#releaseState', nextVersion);
        await download.click();
        await waitForText('#releaseState', '退出游戏后自动安装');
        assert.equal(calls.at(-1), '/queue');
        assert(!await install.isVisible(), 'the game shows a queued handoff, not a separate install button');
        await cancel.click();
        await waitForText('#releaseState', '已取消');
        assert.equal(calls.at(-1), '/cancel');
        await open();
        await download.click();
        await waitForText('#releaseState', 'CNB · 1.0 / 8.0 MB');
        assert.equal(calls.at(-1), '/download', 'an old cancelled game queue does not hide a new browser download');
        assert.deepEqual(errors, []);
        console.log('PASS ' + edition + ' download, progress, cancellation, failure, manual channels, install confirmation, exit reminder and in-game queue.');
    } finally { await context.close(); }
}

(async () => {
    let browser;
    try {
        await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
        browser = await chromium.launch({channel: 'msedge', headless: true});
        const base = 'http://127.0.0.1:' + server.address().port;
        await exercise(browser, 'full', base);
        await exercise(browser, 'lite', base);
    } finally {
        await browser?.close();
        server.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
