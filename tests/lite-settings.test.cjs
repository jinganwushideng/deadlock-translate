const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const {localPortPair, waitForBackend} = require('./helpers/backend-startup.cjs');
const {randomBytes} = require('node:crypto');
const {spawn, execFileSync} = require('node:child_process');
const {chromium} = require('playwright');
const {liteVersion: version} = require('../version.json');

const runtime = process.env.DLT_TEST_RUNTIME || path.resolve(__dirname, '../dist/DeadlockTranslate-Lite-' + version);
const state = fs.mkdtempSync(path.join(os.tmpdir(), 'dlt-lite-settings-'));
const pairing = randomBytes(24).toString('hex');
const pairingFile = path.join(state,'pairing.key');
fs.writeFileSync(pairingFile,pairing);
const terms = [{source:'尖尖头',target:'大和',english:'Yamato',kind:'name',ambiguous:false}];
const original = {incomingTargetLanguage:'ja', outgoingTargetLanguage:'custom', outgoingCustomLanguage:'荷兰语',
    outgoingCustomLanguageCode:'nl', outgoingHotkey:'F8', mode:'quality', outgoingMode:'quality',
    incomingDisplayMode:'independent', voiceInputEnabled:true, buildTextAutoEnabled:true};
for (const [name,value] of [['settings',original],['terms',terms]])
    fs.writeFileSync(path.join(state,name+'.json'),JSON.stringify(value));
const delay = ms => new Promise(resolve => setTimeout(resolve,ms));
const privacy = {
    key:'lite-private-test-key-0139', model:'lite-private-model-0139', url:'https://lite-private.example.invalid',
    prompt:'lite-private-prompt-0139', text:'lite-private-chat-0139', sender:'lite-private-sender-0139',
    job:'lite-private-job-0139', installer:'lite-private-installer-0139'
};
const diagnosticsDir = path.join(state,'diagnostics');

async function verifyArchive(response, expectedPackages) {
    assert.equal(response.status(),200);
    const {file} = await response.json();
    assert.equal(path.dirname(file),diagnosticsDir);
    assert.equal(path.extname(file),'.zip');
    assert.equal(fs.readdirSync(diagnosticsDir).length,expectedPackages);
    const archive = JSON.parse(execFileSync('python',['-c',
        'import json, sys, zipfile\nwith zipfile.ZipFile(sys.argv[1]) as z:\n assert z.testzip() is None\n print(json.dumps({name: z.read(name).decode("utf-8") for name in z.namelist()}))',
        file],{encoding:'utf8'}));
    assert.equal(JSON.parse(archive['status.json']).version,version);
    assert.equal(JSON.parse(archive['settings-summary.json']).hasIncomingCustomTone,true);
    assert.match(archive['logs/runtime-0.jsonl'],/"event":"GameEvent"/);
    assert.equal(JSON.parse(archive['installer-status.json']).outcome,'located');
    assert.equal(JSON.parse(archive['Deadlock/game-log-summary.json']).includesRawDumps,false);
    assert(archive['process-state.json'] && archive['installer/installer-history.log']);
    for (const name of Object.keys(archive))
        assert.match(name,/^(README\.txt|status\.json|settings-summary\.json|installer-status\.json|installer\/(installer-history\.log|installer-events-history\.jsonl)|process-state\.json|Deadlock\/game-log-summary\.json|logs\/(runtime-\d+|backup-maintenance)\.jsonl)$/);
    for (const sample of [...Object.values(privacy),pairing])
        assert(!Object.values(archive).some(contents => contents.includes(sample)),'private fixture excluded from all ZIP entries');
    return file;
}

(async () => {
    const [http, https] = await localPortPair();
    const base = 'http://localhost:' + http;
    const gameOrigin = 'https://localhost:' + https;
    const child = spawn(path.join(runtime,'DeadlockTranslate.exe'),
        ['--no-shell','--no-hotkey','--data-dir',state,'--pairing-file',pairingFile,'--port',String(http),'--https-port',String(https)],
        {cwd:runtime,windowsHide:true,stdio:'ignore'});
    const key = pairing;
    let browser;
    try {
        await waitForBackend(child,http,https);
        browser = await chromium.launch({channel:'msedge',headless:true});
        const page = await browser.newPage({viewport:{width:1280,height:900},ignoreHTTPSErrors:true});
        const errors = [];
        page.on('pageerror', error => errors.push(error.message));
        await page.goto(gameOrigin+'/in-game/'+key+'?windowProtocol=2&windowLoad=1');
        await page.waitForFunction(() => document.title.startsWith('DLTSETTINGS:ready:'));
        assert.equal(await page.locator('#configSaveBadge').getAttribute('data-state'),'clean');
        assert.equal(await page.locator('[data-lite-page]').count(),4);
        assert.equal(await page.locator('#mode').inputValue(),'fast');
        assert.equal(await page.locator('#incomingTargetLanguage').inputValue(),'ja');
        assert.equal(await page.locator('#myMemoryChat').isChecked(),false);
        await page.locator('#myMemoryChat').check();
        await page.locator('#saveLite').click();
        await page.waitForFunction(async()=> (await (await fetch('/api/config')).json()).settings.myMemoryChat === true);
        assert(await page.locator('#testMyMemory').isVisible());
        await page.locator('#myMemoryChat').uncheck();
        await page.locator('#saveLite').click();
        await page.waitForFunction(async()=> (await (await fetch('/api/config')).json()).settings.myMemoryChat === false);
        console.log('PASS Lite free chat requires explicit choice and opt-out persists');
        assert.equal(await page.locator('#incomingSkipChinese').isChecked(),false);
        await page.locator('#incomingSkipChinese').check();
        await page.locator('#saveLite').click();
        await page.waitForFunction(async()=> (await (await fetch('/api/config')).json()).settings.incomingSkipChinese === true);
        await page.waitForFunction(() => document.querySelector('#configSaveBadge').dataset.state === 'saved');
        assert(await page.locator('#providerCard').isHidden());
        await page.locator('#mode').selectOption('quality');
        await page.locator('#providerCard').waitFor({state:'visible'});
        await page.locator('#mode').selectOption('fast');
        await page.locator('[data-lite-page="outgoing"]').click();
        assert.equal(await page.locator('#outgoingMode').inputValue(),'fast');
        assert.equal(await page.locator('#outgoingTargetLanguage').inputValue(),'custom');
        assert.equal(await page.locator('#outgoingCustomLanguageCode').inputValue(),'nl');
        assert.equal(await page.locator('#outgoingHotkey').inputValue(),'F8');
        await page.locator('#outgoingEnabled').uncheck();
        await page.locator('#saveLite').click();
        await page.waitForFunction(() => document.querySelector('#sendKeyStatus').textContent.includes('发送翻译已关闭'));
        await page.locator('#outgoingEnabled').check();
        await page.locator('#sendKey').selectOption('F9');
        await page.locator('#saveLite').click();
        await page.waitForFunction(() => document.querySelector('#sendKeyStatus').textContent === '已保存 F9');
        await page.reload();
        await page.waitForFunction(() => document.title.startsWith('DLTSETTINGS:ready:'));
        assert.equal(await page.locator('#incomingSkipChinese').isChecked(),true);
        await page.locator('[data-lite-page="outgoing"]').click();
        assert.equal(await page.locator('#sendKey').inputValue(),'F9');
        const recordingId = 'a'.repeat(32);
        let recorderReleased = false;
        await page.route(/\/api\/hotkey\/recording(?:\/[a-f0-9]+)?$/, route => {
            const method = route.request().method();
            if (method === 'DELETE') recorderReleased = true;
            return route.fulfill({json:method === 'GET' ? {id:recordingId,state:'completed',binding:'RAlt+Space'} : {id:recordingId}});
        });
        await page.locator('#recordSendKey').click();
        await page.waitForFunction(() => document.querySelector('#sendKeyStatus').textContent === '已保存 RAlt+Space');
        assert(recorderReleased);
        assert.equal(await page.locator('#sendAlt').inputValue(),'RAlt');
        assert.equal(await page.locator('#sendKey').inputValue(),'Space');
        assert.equal(await page.locator('#outgoingDisplayMode').isChecked(),false);
        await page.locator('#outgoingDisplayMode').check();
        const [saved] = await Promise.all([
            page.waitForResponse(response => response.url() === gameOrigin+'/api/config' && response.request().method() === 'PUT'),
            page.locator('#saveLite').click()
        ]);
        const config = (await saved.json()).settings;
        assert.equal(config.outgoingDisplayMode,'bilingual');
        assert.equal(config.outgoingSplitLong,true);
        assert.equal(config.outgoingHotkey,'RAlt+Space');
        assert.equal(config.outgoingEnabled,true);
        assert.equal(config.outgoingSeparateBilingual,false);
        assert.equal(config.incomingDisplayMode,'native');
        assert.equal(config.voiceInputEnabled,false);
        assert.equal(config.buildTextAutoEnabled,false);
        await page.locator('[data-lite-page="glossary"]').click();
        assert.equal(await page.locator('#termsSaveBadge').getAttribute('data-state'),'clean');
        assert.equal(await page.locator('#termRows input').first().inputValue(),'尖尖头');
        await page.locator('#termRows input').first().click();
        await page.waitForFunction(() => document.querySelector('#termsSaveBadge').dataset.state === 'editing');
        await page.keyboard.press('Escape');
        await page.waitForFunction(() => document.querySelector('#termsSaveBadge').dataset.state === 'clean');
        await page.locator('#addTerm').click();
        await page.locator('#inputRecoveryButton').click();
        await page.locator('#directSettingsInput').click();
        const row = page.locator('#termRows tr').first();
        await row.getByRole('textbox',{name:'匹配词',exact:true}).fill('大和哥');
        await row.getByRole('textbox',{name:'中文译名',exact:true}).fill('大和');
        await row.getByRole('textbox',{name:'标准英文名',exact:true}).fill('Yamato');
        await page.locator('#termSearch').click();
        await page.waitForFunction(() => document.querySelector('#termSaveStatus').textContent.includes('词库已保存'));
        assert.equal(await page.locator('#termsSaveBadge').getAttribute('data-state'),'saved');
        const reply = await page.evaluate(async () => (await (await fetch('/api/test',{
            method:'POST',headers:{'Content-Type':'application/json','X-DLT-Request':'1'},
            body:JSON.stringify({direction:'outgoing',provider:'fast',text:'大和哥'})
        })).json()));
        assert.equal(reply.translation,'Yamato');
        const health = await (await fetch(base+'/health')).json();
        let sequence = 0;
        async function exchange(delta = {}) {
            const response = await fetch(base+'/game/'+key,{
                method:'POST', headers:{'Content-Type':'application/json',Origin:base},
                body:JSON.stringify({session:'lite-send-regression',seq:++sequence,
                    clientVersion:health.version,clientBuildId:health.buildId,multipartSupported:true, ...delta})
            });
            assert(response.ok,await response.clone().text());
            return response.json();
        }
        const queued = await exchange({chatOpen:true,outgoing:[
            {id:'one',text:'大和哥',channel:'team',holdForInput:true,displayMode:'translation'}
        ]});
        assert(!queued.outgoing.some(item => item.state === 'ready'));
        await exchange({chatOpen:false,outgoingStatus:[
            {seq:1,id:'one',part:0,state:'capture_ready',channel:'team',at:0}
        ]});
        let ready;
        for (let i=0; i<20 && !ready; i++) {
            ready=(await exchange()).outgoing.find(item => item.state === 'ready');
            if (!ready) await delay(100);
        }
        assert.equal(ready?.sendText,'Yamato');
        assert.equal(ready?.channel,'team');
        assert.deepEqual(JSON.parse(fs.readFileSync(path.join(state,'settings.json'))),original);
        assert.deepEqual(JSON.parse(fs.readFileSync(path.join(state,'terms.json'))),terms);
        await page.locator('[data-lite-page="outgoing"]').click();
        await page.locator('#outgoingMode').selectOption('quality');
        await page.locator('#llmBaseUrl').fill('https://custom.example.test/v1');
        await page.locator('#model').fill('custom-chat-test');
        await page.locator('#llmKey').fill('fixture-test-only-key');
        const [llmSaved] = await Promise.all([
            page.waitForResponse(response => response.url() === gameOrigin+'/api/config' && response.request().method() === 'PUT'),
            page.locator('#saveLite').click()
        ]);
        const llm = await llmSaved.json();
        assert.equal(llm.settings.llmPreset,'custom');
        assert.equal(llm.settings.llmCustomBaseUrl,'https://custom.example.test/v1');
        assert.equal(llm.settings.llmCustomModel,'custom-chat-test');
        assert.equal(llm.settings.llmKey,null);
        assert.equal(llm.hasLlmKey,true);
        await page.waitForFunction(() => document.querySelector('#configSaveBadge').dataset.state === 'saved');
        let respond, rejected, corrected = 0;
        const held = new Promise(r=>respond=r), invalid = new Promise(r=>rejected=r);
        const staleValidation = async route => {
            if (route.request().method() !== 'PUT') return route.continue();
            const model = route.request().postDataJSON().model;
            if (model === '') {
                const response = await route.fetch();
                rejected(response.status());
                await held;
                return route.fulfill({response});
            }
            if (model === 'corrected-model') corrected++;
            return route.continue();
        };
        await page.route('**/api/config',staleValidation);
        try {
            await page.locator('#model').fill('');
            await page.locator('#saveLite').click();
            assert.equal(await Promise.race([invalid,delay(8000).then(()=>0)]),400);
            await page.locator('#model').fill('corrected-model');
            await page.locator('#model').blur();
        } finally { respond(); }
        await page.waitForFunction(() => document.querySelector('#configSaveBadge').dataset.state === 'saved');
        assert.equal(corrected,1);
        assert.equal(await page.evaluate(async () => (await (await fetch('/api/config')).json()).settings.model),'corrected-model');
        await page.unroute('**/api/config',staleValidation);
        console.log('PASS Lite delayed validation failure does not suppress the next edit');
        const prompt = {incoming:'用中文战术口语。\n保留报点方向。', outgoing:'语气简短礼貌。\n保留技能名。'};
        for (const direction of ['incoming','outgoing']) {
            await page.locator('[data-lite-page="'+direction+'"]').click();
            const field = page.locator('#'+direction+'CustomTone');
            assert(await field.isHidden());
            await page.locator('#'+direction+'Tone').selectOption('custom');
            await field.fill(prompt[direction]);
            await page.locator('#saveLite').click();
            await page.waitForFunction(async ({direction,text})=>{
                const settings=(await (await fetch('/api/config')).json()).settings;
                return settings[direction+'Tone']==='custom' && settings[direction+'CustomTone']===text;
            }, {direction,text:prompt[direction]});
        }
        await page.reload();
        await page.waitForFunction(() => document.title.startsWith('DLTSETTINGS:ready:'));
        assert.equal(await page.locator('#incomingCustomTone').inputValue(),prompt.incoming);
        await page.locator('[data-lite-page="outgoing"]').click();
        assert.equal(await page.locator('#outgoingCustomTone').inputValue(),prompt.outgoing);
        await page.locator('#outgoingMode').selectOption('fast');
        await page.locator('#saveLite').click();
        await page.waitForFunction(async()=> (await (await fetch('/api/config')).json()).settings.outgoingMode==='fast');
        assert.equal(await page.locator('#outgoingCustomTone').inputValue(),prompt.outgoing);
        await page.locator('[data-lite-page="author"]').click();
        assert((await page.locator('#author').innerText()).includes('ともり_一生'));
        assert((await page.locator('#author').innerText()).includes('923443423'));
        assert.equal(await page.locator('#installedLiteVersion').innerText(),version);
        const qr = page.locator('.lite-author-qr');
        await page.waitForFunction(() => document.querySelector('.lite-author-qr').naturalHeight > 0);
        assert(await qr.evaluate(img => Math.abs(img.clientHeight / img.clientWidth - img.naturalHeight / img.naturalWidth) < .025));
        let view = {currentVersion:version,lastChecked:'2026-11-27T00:00:00Z',available:false};
        await page.route('**/api/updates/check',route=>route.fulfill({json:view}));
        await page.locator('#checkUpdates').click();
        await page.waitForFunction(()=>document.querySelector('#releaseState').textContent==='在线渠道暂无精简版安装包。');
        assert.equal(await page.locator('#openUpdate').innerText(),'更新（退出游戏后安装）');
        view = {...view,version:'0.1.10',publishedVersion:'0.1.10',available:true};
        await page.locator('#checkUpdates').click();
        await page.waitForFunction(()=>document.querySelector('#releaseState').textContent==='可更新到精简版 0.1.10');
        await page.locator('#openUpdate').waitFor({state:'visible'});
        await page.route('**/api/updates',route=>route.fulfill({json:view}));
        await page.route('**/api/updates/queue',route=>{
            view = {...view,queue:{state:'waiting',version:'0.1.10'}};
            return route.fulfill({json:view});
        });
        await page.route('**/api/updates/cancel',route=>{
            view = {...view,queue:{state:'cancelled'}};
            return route.fulfill({json:view});
        });
        await page.locator('#openUpdate').click();
        await page.waitForFunction(()=>document.querySelector('#releaseState').textContent.includes('退出游戏后自动安装'));
        await page.locator('#cancelLiteUpdate').click();
        await page.waitForFunction(()=>document.querySelector('#releaseState').textContent.includes('已取消'));
        assert.deepEqual(await page.evaluate(async key => [
            (await fetch('/api/voice')).status, (await fetch('/build-text/'+key)).status
        ],key),[404,404]);

        const session = await fetch(base+'/control/'+key+'/session',{method:'POST'}).then(res=>res.json());
        const login = await fetch(session.url,{redirect:'manual'});
        const cookie = login.headers.get('set-cookie').split(';')[0];
        const headers = {Cookie:cookie,Origin:base,'Content-Type':'application/json','X-DLT-Request':'1'};
        const postExport = requestHeaders => fetch(base+'/api/diagnostics/export',{
            method:'POST',headers:requestHeaders,body:'{}'
        });
        assert.equal((await postExport({...headers,Cookie:''})).status,401);
        assert.equal((await postExport({...headers,Origin:'https://invalid.example'})).status,403);
        assert.equal((await postExport({...headers,'X-DLT-Request':''})).status,403);
        assert(!fs.existsSync(diagnosticsDir));
        const configuration = await (await fetch(base+'/api/config',{headers})).json();
        const privacyConfiguration = await fetch(base+'/api/config',{method:'PUT',headers,body:JSON.stringify({
            ...configuration.settings, llmKey:privacy.key, model:privacy.model, llmBaseUrl:privacy.url,
            incomingTone:'custom', incomingCustomTone:privacy.prompt
        })});
        assert.equal(privacyConfiguration.status,200);
        assert.equal((await privacyConfiguration.json()).hasLlmKey,true);
        fs.writeFileSync(path.join(state,'installer-status.json'),JSON.stringify({
            action:'Inspect',mode:'Auto',outcome:'located',privatePath:privacy.installer
        }));
        const game = await fetch(base+'/game/'+key,{method:'POST',headers,body:JSON.stringify({
            session:'lite-diagnostics-fixture',seq:1,messages:[{id:privacy.job,text:privacy.text,
                sender:privacy.sender,channel:'team',contextOnly:true}],poll:[],
            logs:[{seq:1,code:'hotkey-captured',job:privacy.job,channel:'team'}]
        })});
        assert.equal(game.status,200);
        assert.equal((await game.json()).logAck,1);

        let failedGlossaryWrites = 0, finishFailure, reportFailedWrite;
        const allowFailure = new Promise(resolve => { finishFailure = resolve; });
        const failedWrite = new Promise(resolve => { reportFailedWrite = resolve; });
        const failGlossarySave = async route => {
            if (route.request().method() !== 'PUT') return route.fallback();
            failedGlossaryWrites++;
            reportFailedWrite();
            await allowFailure;
            return route.fulfill({status:503,json:{error:'模拟词库暂不可写'}});
        };
        await page.route('**/api/terms', failGlossarySave);
        await page.locator('[data-lite-page="glossary"]').click();
        await page.locator('#inputRecoveryButton').click();
        await page.locator('#directSettingsInput').click();
        const edited = page.locator('#termRows tr').first().getByRole('textbox',{name:'中文译名',exact:true});
        await edited.fill('大和测试');
        await page.locator('[data-lite-page="outgoing"]').click();
        await page.keyboard.press('Escape');
        await Promise.race([failedWrite, delay(3000).then(() => assert.fail('Escape did not submit the glossary'))]);
        assert.equal(await page.locator('#termsSaveBadge').getAttribute('data-state'),'saving');
        await page.keyboard.press('Escape');
        assert(await page.locator('#outgoing').isVisible());
        finishFailure();
        await page.locator('#glossary').waitFor({state:'visible'});
        assert.equal(await page.locator('#termsSaveBadge').getAttribute('data-state'),'failed');
        assert.match(await page.locator('#termSaveStatus').innerText(),/草稿已保留.*模拟词库暂不可写/);
        assert.equal(await edited.inputValue(),'大和测试');
        for (let i=0; i<3; i++) await page.keyboard.press('Escape');
        assert.equal(failedGlossaryWrites,1);
        assert.match(await page.title(),/:save:glossary:load:1$/);
        await page.unroute('**/api/terms',failGlossarySave);
        await page.locator('#saveTerms').click();
        await page.waitForFunction(() => document.title.endsWith(':save:clean:load:1'));

        const rejectConfigSave = route => route.request().method() === 'PUT'
            ? route.fulfill({status:409,json:{error:'fixture conflict'}}) : route.fallback();
        await page.route('**/api/config',rejectConfigSave);
        await page.locator('[data-lite-page="incoming"]').click();
        const skipChinese = page.locator('#incomingSkipChinese');
        assert(await skipChinese.isChecked());
        await skipChinese.uncheck();
        assert.equal(await page.locator('#configSaveBadge').getAttribute('data-state'),'pending');
        await page.waitForFunction(() => document.querySelector('#configSaveBadge').dataset.state === 'conflict');
        assert(!(await skipChinese.isChecked()));
        assert.match(await page.locator('#configSaveDetail').innerText(),/草稿仍保留/);
        await page.locator('[data-lite-page="author"]').click();
        const exportButton = page.getByRole('button',{name:'导出诊断日志',exact:true});
        const diagnosticStatus = page.locator('#liteDiagnosticsStatus');
        assert.match(await page.locator('#liteDiagnosticsHelp').innerText(),/本机运行状态.*安装记录.*游戏报错摘要.*不含崩溃转储、聊天正文、译文、API 密钥.*先检查内容，再私发给项目维护者/);
        assert.match(await page.locator('.lite-diagnostics').innerText(),/Export-Diagnostics\.cmd.*更多选项 → 导出完整日志…/s);
        let exportRequests = 0, releaseExport, markExportRequested;
        const allowExport = new Promise(resolve => { releaseExport = resolve; });
        const exportRequested = new Promise(resolve => { markExportRequested = resolve; });
        await page.route('**/api/diagnostics/export',async route => {
            exportRequests++;
            markExportRequested();
            await allowExport;
            return route.continue();
        });
        // A file occupying this temporary directory path makes the real backend return an export error.
        fs.writeFileSync(diagnosticsDir,'write failure fixture');
        const failedExport = page.waitForResponse(res=>new URL(res.url()).pathname==='/api/diagnostics/export');
        await exportButton.click();
        try {
            await Promise.race([exportRequested,delay(3000).then(()=>assert.fail('no export request'))]);
            assert(await exportButton.isDisabled());
            assert.match(await diagnosticStatus.innerText(),/正在打包/);
            await exportButton.evaluate(button=>{
                button.click();
                button.dispatchEvent(new MouseEvent('click',{bubbles:true}));
            });
        } finally { releaseExport(); }
        assert.equal((await failedExport).status(),500);
        await page.waitForFunction(()=>document.querySelector('#liteDiagnosticsStatus').textContent.includes('再点击重试'));
        assert.equal(exportRequests,1);
        assert(await exportButton.isEnabled());
        fs.unlinkSync(diagnosticsDir);
        const retryExport = page.waitForResponse(res=>new URL(res.url()).pathname==='/api/diagnostics/export');
        await exportButton.click();
        const gameArchive = await verifyArchive(await retryExport,1);
        await page.waitForFunction(file=>document.querySelector('#liteDiagnosticsStatus').textContent.endsWith(file),gameArchive);
        assert.equal(exportRequests,2);
        assert.doesNotMatch(await diagnosticStatus.innerText(),/文件夹已打开|已打开所在/);
        const updatePoll = page.waitForResponse(res=>new URL(res.url()).pathname==='/api/updates');
        await page.locator('#openUpdate').click();
        await page.waitForFunction(()=>document.querySelector('#releaseState').textContent.includes('退出游戏后自动安装'));
        await updatePoll;
        assert.equal(await diagnosticStatus.innerText(),'诊断包已保存到 '+gameArchive);
        await page.locator('#cancelLiteUpdate').click();
        await page.locator('[data-lite-page="incoming"]').click();
        assert.equal(await page.locator('#configSaveBadge').getAttribute('data-state'),'conflict');
        assert(!(await skipChinese.isChecked()));
        await page.locator('#reloadLiteConfig').click();
        await page.waitForFunction(() => document.querySelector('#configSaveBadge').dataset.state === 'clean');
        assert(await skipChinese.isChecked());
        await page.unroute('**/api/config',rejectConfigSave);

        const browserPage = await browser.newPage();
        try {
            await browserPage.goto(session.url);
            assert.equal(browserPage.url(),base+'/');
            await browserPage.locator('[data-lite-page="author"]').click();
            const browserExport = browserPage.waitForResponse(res=>new URL(res.url()).pathname==='/api/diagnostics/export');
            await browserPage.getByRole('button',{name:'导出诊断日志',exact:true}).click();
            const browserArchive = await verifyArchive(await browserExport,2);
            await browserPage.waitForFunction(file=>document.querySelector('#liteDiagnosticsStatus').textContent.endsWith(file),browserArchive);
            await browserPage.context().clearCookies();
            await browserPage.getByRole('button',{name:'导出诊断日志',exact:true}).click();
            await browserPage.waitForFunction(()=>document.querySelector('#liteDiagnosticsStatus').textContent.includes('设置会话校验失败'));
            assert.equal(fs.readdirSync(diagnosticsDir).length,2);
        } finally { await browserPage.close(); }

        await page.locator('[data-lite-page="glossary"]').click();
        await page.locator('#addTerm').click();
        assert.equal(await page.locator('#termsSaveBadge').getAttribute('data-state'),'pending');
        await page.keyboard.press('Escape');
        await page.waitForFunction(() => document.querySelector('#termsSaveBadge').dataset.state === 'invalid');
        assert.match(await page.locator('#termSaveStatus').innerText(),/请填写匹配词/);
        await page.locator('#discardTermsDraft').click();
        await page.waitForFunction(() => document.querySelector('#termsSaveBadge').dataset.state === 'clean');
        assert.match(await page.locator('#termSaveStatus').innerText(),/已恢复到上次保存/);
        await edited.fill('大和已保存');
        await page.keyboard.press('Escape');
        await page.waitForFunction(() => document.title === 'DLTSETTINGS:close:load:1');
        const persisted = await page.evaluate(async () => (await fetch('/api/terms')).json());
        assert(persisted.some(term => term.source==='大和哥' && term.target==='大和已保存'));
        assert.deepEqual(errors,[]);
        console.log('PASS Lite settings, profile migration, translated send, glossary autosave, save conflicts, repeated Escape, diagnostics export and retry from HTTPS in-game and HTTP browser settings, request authentication and ZIP privacy');
        await page.evaluate(() => fetch('/api/stop',{method:'POST',headers:{'X-DLT-Request':'1'}}));
    } finally {
        if (browser) await browser.close();
        const exited = child.exitCode!==null || child.signalCode!==null;
        if (!exited) {
            const finished = new Promise(resolve => child.once('exit',resolve));
            child.kill();
            await finished;
        }
        const location = fs.realpathSync(state);
        assert.equal(path.dirname(location),fs.realpathSync(os.tmpdir()));
        assert(path.basename(location).startsWith('dlt-lite-settings-'));
        fs.rmSync(location,{recursive:true,force:true,maxRetries:4,retryDelay:100});
    }
})().catch(error => {console.error(error);process.exitCode=1;});
