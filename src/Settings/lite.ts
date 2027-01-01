const $ = <T extends HTMLElement = HTMLElement>(id: string) => document.getElementById(id) as T;
const input = (id: string) => $<HTMLInputElement>(id);
const clone = <T>(value: T): T => JSON.parse(JSON.stringify(value));
const inGame = location.pathname.startsWith('/in-game/');
const loadId = new URLSearchParams(location.search).get('windowLoad') || '';
const windowLoadSuffix = () => /^\d{1,9}$/.test(loadId) ? ':load:' + loadId : '';
const backgroundSuffix = () => inGame ? ':background:static' : '';
const saveSuffix = () => ':save:' + (termsDirty ? 'glossary' : dirty ? 'lite' : 'clean');
let settingsClosing = false, settingsInitialized = false, settingsSignal = 0;
let clipboardInProgress = false, settingsComposing = false;
let dirty = false, saving: Promise<void> | null = null, activePage = 'incoming';
let terms: Term[] = [], savedTerms: Term[] = [], termsTag = '', termsDirty = false, termsSaving = false;
const glossaryAutoSave = true;
let termsSaveTimer: ReturnType<typeof setTimeout> | undefined;
let termsSaveInFlight: Promise<void> | null = null, termsSaveFailed = false;
let settingsRevision = '', current: Record<string, unknown> = {};
let saveTimer: ReturnType<typeof setTimeout> | undefined;
let configSaveFailed = false, configEpoch = 0;

const saveLabels = {
    loading: '正在读取', clean: '无待保存修改', pending: '待保存', editing: '编辑中',
    saving: '正在保存', saved: '已保存', invalid: '需补全或修正', conflict: '有保存冲突',
    failed: '保存失败', unavailable: '读取失败'
};
type SaveState = keyof typeof saveLabels;
type SaveArea = 'config' | 'terms';
const saveBadgeStates: Record<SaveArea, SaveState> = {config: 'loading', terms: 'loading'};

function renderSaveBadge(area: SaveArea) {
    const field = nativeEditorSession?.field;
    const editing = area === 'terms' ? field?.closest('#termRows') : field && fields.includes(field.id);
    const state = editing ? 'editing' : saveBadgeStates[area];
    const badge = $(area + 'SaveBadge');
    if (badge.dataset.state !== state) badge.dataset.state = state;
    const label = (area === 'config' ? '翻译设置' : '词库') + ' · ' + saveLabels[state];
    if (badge.textContent !== label) badge.textContent = label;
}

function setSaveBadge(area: SaveArea, state: SaveState) {
    saveBadgeStates[area] = state;
    renderSaveBadge(area);
}

function setConfigSaveStatus(state: SaveState, message: string) {
    setSaveBadge('config', state);
    $('configSaveDetail').textContent = message;
    $('reloadLiteConfig').hidden = state !== 'conflict';
}

interface Window {
    DltFirstSetup?: (edition: 'lite', navigate: (page: string) => void) => void;
    DltSettingsNavigation?: {locateElement(element: HTMLElement): void};
}

class ApiError extends Error {
    constructor(message: string, public status: number) { super(message); }
}

function notice(message: string, error = false) {
    $('notice').textContent = message;
    $('notice').classList.toggle('error', error);
}

async function api(path: string, method = 'GET', value?: unknown) {
    const headers: Record<string, string> = {'Content-Type': 'application/json', 'X-DLT-Request': '1'};
    if (method === 'PUT' && path === 'config') headers['If-Match'] = '"' + settingsRevision + '"';
    if (method === 'PUT' && path === 'terms') headers['If-Match'] = termsTag;
    const settingsRequest = path === 'terms' || path === 'config';
    const exportRequest = path === 'diagnostics/export';
    const bounded = settingsRequest || exportRequest || path === 'terms/preview' || path.startsWith('native-editor') || path.startsWith('hotkey/recording');
    const controller = bounded && typeof AbortController !== 'undefined' ? new AbortController() : null;
    const timer = controller ? setTimeout(() => controller.abort(), exportRequest ? 30000 : settingsRequest ? 10000 : 5000) : undefined;
    try {
        const response = await fetch('/api/' + path, {
            method, headers, body: value === undefined ? undefined : JSON.stringify(value), signal: controller?.signal
        });
        const body = await response.json().catch(() => ({}));
        if (!response.ok) throw new ApiError(body.error || '设置后台暂不可用，请重试。', response.status);
        if (path !== 'terms') return body;
        const tag = response.headers.get('ETag') || '';
        if (method === 'GET') return {items: body, tag};
        termsTag = tag;
        return body;
    } catch (error) {
        if (settingsRequest && controller?.signal.aborted) throw new Error('后台未及时响应，请重试。');
        if (settingsRequest && error instanceof TypeError) throw new Error('无法连接翻译后台，请先恢复连接。');
        throw error;
    } finally { clearTimeout(timer); }
}

function bind(id: string, action: () => unknown | Promise<unknown>) {
    const button = $<HTMLButtonElement>(id);
    button.addEventListener('click', async () => {
        button.disabled = true;
        try { await action(); }
        catch (error) { notice((error as Error).message, true); }
        finally { button.disabled = false; }
    });
}

function publishSettingsState(state: 'ready' | 'error') {
    if (!inGame || settingsClosing) return;
    renderSaveBadge('config');
    renderSaveBadge('terms');
    if (nativeEditorSession?.id) { publishNativeGeometry(); return; }
    const prefix = 'DLTSETTINGS:' + state + ':';
    const suffix = backgroundSuffix() + saveSuffix() + windowLoadSuffix();
    if (document.title !== prefix + settingsSignal + suffix)
        document.title = prefix + (++settingsSignal) + suffix;
}

function markTermsDraft() {
    const wasDirty = termsDirty;
    termsDirty = true;
    if ($('termConflicts').hidden) termsSaveFailed = false;
    updateTermsHint();
    if (!termsSaving && !termsSaveFailed) {
        setSaveBadge('terms', 'pending');
        setTermSaveStatus('词库修改待保存。填完词条并移开输入焦点后自动保存。');
    }
    if (!wasDirty) publishSettingsState('ready');
    scheduleTermsAutoSave();
}

function scheduleTermsAutoSave() {
    clearTimeout(termsSaveTimer);
    if (!settingsInitialized || !termsDirty || settingsClosing || termsSaveInFlight || termsSaveFailed) return;
    termsSaveTimer = setTimeout(() => {
        const editingTerm = document.activeElement?.matches('#termRows input:not([type="checkbox"])');
        if (settingsComposing || nativeEditorSession || editingTerm) {
            setSaveBadge('terms', 'editing');
            return;
        }
        // An empty row is still being created. Give it time to receive its first value.
        if (terms.some(row => newTermRows.has(row) && !row.source.trim() && !row.target.trim() && !row.english.trim())) return;
        void saveLiteTerms();
    }, 500);
}

function showTermSaveFailure(message: string) {
    termsSaveFailed = true;
    if (activePage !== 'glossary') {
        if (activePage === 'outgoing') void stopRecording();
        showLitePage('glossary');
    }
    const conflict = !$('termConflicts').hidden;
    const invalid = /第 \d+ 条|选词/.test(message);
    setSaveBadge('terms', conflict ? 'conflict' : invalid ? 'invalid' : 'failed');
    setTermSaveStatus(conflict ? '另一窗口也修改了词库。草稿已保留，请在下方核对并合并。' : message, true);
}

function saveLiteTerms(retry = false) {
    if (termsSaveInFlight) return termsSaveInFlight;
    clearTimeout(termsSaveTimer);
    if (!termsDirty || (!retry && termsSaveFailed)) return Promise.resolve();
    if (!$('termConflicts').hidden) return Promise.resolve();
    termsSaveFailed = false;
    setSaveBadge('terms', 'saving');
    termsSaveInFlight = persistTermsDraft().then(() => {
        setSaveBadge('terms', termsDirty ? 'pending' : 'saved');
    }).catch(error => {
        const message = (error as Error).message;
        showTermSaveFailure(message);
        const row = /第 (\d+) 条/.exec(message);
        if (row) focusTerm(Number(row[1]) - 1);
    }).finally(() => {
        termsSaveInFlight = null;
        publishSettingsState('ready');
        scheduleTermsAutoSave();
    });
    return termsSaveInFlight;
}

const fields = [
    'modelOnly', 'myMemoryChat', 'codexEnabled', 'codexModel', 'codexHotkey', 'codexFallbackLlm',
    'enabled', 'incomingTargetLanguage', 'incomingSkipChinese', 'incomingCustomLanguage', 'incomingCustomLanguageCode', 'mode',
    'incomingTone', 'incomingCustomTone', 'outgoingTone', 'outgoingCustomTone',
    'outgoingEnabled','outgoingTermHints','outgoingTermHintDisplay','outgoingTermHintModifier', 'outgoingTargetLanguage', 'outgoingCustomLanguage', 'outgoingCustomLanguageCode',
    'outgoingHotkey', 'outgoingMode', 'outgoingDisplayMode', 'llmBaseUrl', 'model', 'heroNameCorrection'
];

const modifiers = ['Ctrl', 'Alt', 'Shift'];
const sendOptions = [...modifiers, 'Key'];
const chordKeys = [...'ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789', 'Space', 'Enter', 'Tab',
    ...Array.from({length: 12}, (_, index) => 'F' + (index + 1))];
const chordLabels: Record<string, string> = {Space:'空格'};
for (const key of chordKeys) {$<HTMLSelectElement>('sendKey').add(new Option(chordLabels[key] || key,key));$<HTMLSelectElement>('codexKey').add(new Option(chordLabels[key] || key,key));}
for (const name of modifiers) {
    const select = $<HTMLSelectElement>('send' + name);
    select.add(new Option('无',''));
    for (const [label, prefix] of [['任一',''], ['左','L'], ['右','R']])
        select.add(new Option(label + ' ' + name,prefix + name));
}

let recordingGeneration = 0, recordingId = '', recordingActive = false;
let recordingTimer: ReturnType<typeof setTimeout> | undefined;

function syncSendOptions(binding: string) {
    const pieces = binding.split('+');
    for (const name of modifiers)
        input('send' + name).value = pieces.slice(0,-1).find(piece => piece.endsWith(name)) || '';
    input('sendKey').value = pieces[pieces.length - 1];
}
function syncCodexOptions(binding: string) {
    const pieces = binding.split('+');
    for (const name of modifiers)
        input('codex' + name).value = pieces.slice(0,-1).find(piece => piece.endsWith(name)) || '';
    input('codexKey').value = pieces[pieces.length - 1];
    $('codexKeyStatus').textContent = '已保存 ' + String(current.codexHotkey || 'LAlt+Space') + (current.codexEnabled === false ? ' · Codex CLI 未启用。' : '');
}

function displaySendKey() {
    const saved = String(current.outgoingHotkey || 'LAlt+Space');
    const key = input('outgoingHotkey').value;
    $('sendKeyStatus').textContent = (current.outgoingEnabled === false ? '发送翻译已关闭。' : '') +
        '已保存 ' + saved + (saved === key ? '' : ' · 待保存 ' + key);
}

function stageSendKey(binding: string) {
    input('outgoingHotkey').value = binding;
    syncSendOptions(binding);
    refreshChatProfile();
    markConfigDraft();
    displaySendKey();
}
function stageCodexHotkey(binding: string) {
    input('codexHotkey').value = binding;
    syncCodexOptions(binding);
    refreshChatProfile();
    markConfigDraft();
}

for (const name of sendOptions) input('send' + name).addEventListener('change', () => {
    if (!settingsInitialized) return;
    void stopRecording();
    stageSendKey(sendOptions.map(part => input('send' + part).value).filter(Boolean).join('+'));
});

async function stopRecording() {
    const id = recordingId;
    recordingId = '';
    recordingActive = false;
    recordingGeneration++;
    clearTimeout(recordingTimer);
    $('recordSendKey').textContent = '录制快捷键';
    $('recordCodexHotkey').textContent = '录制 Codex 快捷键';
    if (id) try { await api('hotkey/recording/' + id, 'DELETE'); } catch {}
}

async function pollRecording(id: string, generation: number) {
    if (settingsClosing || generation !== recordingGeneration) return;
    let result;
    try {
        result = await api('hotkey/recording/' + id);
    } catch (error) {
        if (generation !== recordingGeneration) return;
        void stopRecording();
        notice((error as Error).message,true);
        return;
    }
    if (generation !== recordingGeneration) return;
    if (result.state === 'completed' && typeof result.binding === 'string' && result.binding) {
        const target = recordingTarget;
        void stopRecording();
        if (target === 'codex') stageCodexHotkey(result.binding); else stageSendKey(result.binding);
        await saveConfig().catch(() => {});
        return;
    }
    if (result.state !== 'arming' && result.state !== 'recording') {
        void stopRecording();
        notice(result.error || '录制已结束。', Boolean(result.error));
        return;
    }
    notice(result.error || (result.state === 'arming' ? '先松开所有按键…'
        : '按下快捷键录制，剩余 ' + result.secondsRemaining + ' 秒。'));
    recordingTimer = setTimeout(() => void pollRecording(id,generation),250);
}

let recordingTarget = '';
async function startRecording(target = '') {
    if (!settingsInitialized) return;
    if (recordingActive) { await stopRecording(); notice('已取消录制。'); return; }
    recordingTarget = target;
    await commitNativeEditor();
    const generation = ++recordingGeneration;
    recordingActive = true;
    $(target === 'codex' ? 'recordCodexHotkey' : 'recordSendKey').textContent = '取消录制';
    try {
        const result = await api('hotkey/recording','POST',{inGame});
        if (typeof result.id !== 'string' || !/^[a-f0-9]{32}$/i.test(result.id)) throw new Error('录制未能启动，可使用下拉选项。');
        if (generation !== recordingGeneration) { await api('hotkey/recording/' + result.id,'DELETE'); return; }
        recordingId = result.id;
        void pollRecording(recordingId, generation);
    } catch (error) {
        if (generation !== recordingGeneration) return;
        await stopRecording();
        throw error;
    }
}
bind('recordSendKey', () => startRecording());
bind('recordCodexHotkey', () => startRecording('codex'));
for (const name of sendOptions) input('codex' + name).addEventListener('change', () => {
    if (!settingsInitialized) return;
    void stopRecording();
    stageCodexHotkey(sendOptions.map(part => input('codex' + part).value).filter(Boolean).join('+'));
});
input('codexHotkey').addEventListener('input', () => { void stopRecording(); syncCodexOptions(input('codexHotkey').value); });
setupFreeChat(() => saveConfig());
setupChatProfile(stageSendKey, stageCodexHotkey, refreshVisibility);
bind('resetSendKey', async () => { await stopRecording(); stageSendKey('LAlt+Space'); });
bind('resetCodexHotkey', async () => { await stopRecording(); stageCodexHotkey('LAlt+Space'); });
document.addEventListener('visibilitychange', () => { if (document.hidden) void stopRecording(); });
window.addEventListener('pagehide', () => void stopRecording());

function refreshVisibility() {
    for (const direction of ['incoming', 'outgoing']) {
        $(direction + 'CustomFields').hidden = input(direction + 'TargetLanguage').value !== 'custom';
        const customTone = input(direction + 'Tone').value === 'custom';
        $(direction + 'CustomToneFields').hidden = !customTone;
        $<HTMLTextAreaElement>(direction + 'CustomTone').disabled = !customTone;
    }
    refreshChatProfile();
    const quality = activePage === 'incoming' ? input('modelOnly').checked || input('mode').value === 'quality'
        : activePage === 'outgoing' && (input('modelOnly').checked || input('outgoingMode').value === 'quality');
    $('providerCard').hidden = !quality;
    const override = current.llmIndependentProfiles && current[activePage + 'Model'];
    const modelHint = $('providerModelHint');
    modelHint.hidden = !override;
    modelHint.textContent = override ? `当前${activePage === 'incoming' ? '接收' : '发送'}使用独立模型 ${override}，可在完整版更改。` : '';
}

function markSourcePreferences(){markConfigDraft();}
function settingsValues() {
    const draft: Record<string, unknown> = {};
    for (const key of fields) {
        const element = input(key);
        draft[key] = key === 'outgoingDisplayMode' ? (element.checked ? 'bilingual' : 'translation')
            : element.type === 'checkbox' ? element.checked : element.value.trim();
    }
    draft.disabledTermSources=Array.from(disabledSources.values());
    return draft;
}

function llmPresetFields(values: Record<string, unknown>) {
    if (values.llmBaseUrl === current.llmBaseUrl && values.model === current.model) return {};
    const address = String(values.llmBaseUrl);
    const presetModels = ['deepseek-flash', 'deepseek-v4-pro'];
    const useDeepSeekPreset = /^https:\/\/api\.deepseek\.com(?::443)?(?:\/v1)?(?:\/chat\/completions|\/)?$/i.test(address)
        && current.llmPreset !== 'custom'
        && [values.model, current.incomingModel, current.outgoingModel].every(name => !name || presetModels.includes(String(name)));
    return useDeepSeekPreset ? {llmPreset: 'deepseek'}
        : {llmPreset: 'custom', llmCustomBaseUrl: values.llmBaseUrl, llmCustomModel: values.model};
}

async function saveConfig() {
    if (!settingsInitialized) return;
    try {
        if (settingsComposing) throw new Error('请先完成输入法选词。');
        await commitNativeEditor();
    } catch (error) {
        setConfigSaveStatus('editing', (error as Error).message);
        throw error;
    }
    if (saving) await saving;
    if (!dirty) return;
    const epoch = configEpoch, values = settingsValues(), key = input('llmKey').value.trim();
    for (const [direction, label] of [['incoming', '接收'], ['outgoing', '发送']]) {
        if (values[direction + 'Tone'] === 'custom' && !values[direction + 'CustomTone']) {
            const message = `请填写${label}自定义提示词，或选择「不调整」。`;
            configSaveFailed = true;
            setConfigSaveStatus('invalid', message);
            throw new Error(message);
        }
    }
    configSaveFailed = false;
    setConfigSaveStatus('saving', '正在将收发设置写入本机…');
    saving = (async () => {
        try {
            const result = await api('config', 'PUT', {...current, ...values, ...llmPresetFields(values), ...(key ? {llmKey: key} : {})});
            current = result.settings;
            settingsRevision = result.revision;
            if (input('outgoingHotkey').value === values.outgoingHotkey) {
                input('outgoingHotkey').value = String(result.settings.outgoingHotkey);
                values.outgoingHotkey = result.settings.outgoingHotkey;
                syncSendOptions(String(values.outgoingHotkey));
            }
            displaySendKey();
            if (key && input('llmKey').value.trim() === key) input('llmKey').value = '';
            input('llmKey').placeholder = result.hasLlmKey ? '已保存 · 留空保持不变' : '填写密钥';
            dirty = JSON.stringify(settingsValues()) !== JSON.stringify(values) || !!input('llmKey').value.trim();
            setConfigSaveStatus(dirty ? 'pending' : 'saved', dirty ? '还有新修改，等待自动保存。' : '收发设置已保存到本机。');
        } catch (error) {
            // Only a newer edit can supersede a validation error. Preserve conflict and network failures.
            if (error instanceof ApiError && error.status === 400 && configEpoch !== epoch) {
                configSaveFailed = false;
                setConfigSaveStatus('pending', '有新修改，完成输入后会自动保存。');
                throw error; // A failed save must still prevent the window from closing.
            }
            configSaveFailed = true;
            const conflict = error instanceof ApiError && error.status === 409;
            setConfigSaveStatus(conflict ? 'conflict' : 'failed', conflict
                ? '另一窗口已保存翻译设置。当前草稿仍保留。如需采用已保存的设置，可放弃本页草稿后重新读取。'
                : '当前草稿已保留。' + (error as Error).message + ' 可以点击「保存翻译设置」重试。');
            throw error;
        } finally {
            saving = null;
            publishSettingsState('ready');
            scheduleAutoSave();
        }
    })();
    await saving;
}

function scheduleAutoSave() {
    clearTimeout(saveTimer);
    if (!dirty || settingsClosing || saving || configSaveFailed) return;
    saveTimer = setTimeout(() => {
        const editingText = document.activeElement?.matches('textarea, input:not([type="checkbox"])');
        if (settingsComposing || nativeEditorSession || editingText) {
            setSaveBadge('config', 'editing');
            return;
        }
        void saveConfig().catch(() => {});
    }, 500);
}

function markConfigDraft() {
    configEpoch++;
    const wasDirty = dirty;
    dirty = true;
    configSaveFailed = false;
    if (!saving) setConfigSaveStatus('pending', '收发设置有修改。完成输入后会自动保存，也可以手动保存。');
    if (!wasDirty) publishSettingsState('ready');
    scheduleAutoSave();
}

for (const event of ['input', 'change']) document.addEventListener(event, e => {
    const target = e.target as HTMLElement;
    if (!settingsInitialized || clipboardInProgress) return;
    if (target.closest('#termRows')) { markTermsDraft(); return; }
    if (fields.includes(target.id) || target.id === 'llmKey') {
        markConfigDraft();
        refreshVisibility();
    }
});
document.addEventListener('focusout', () => { scheduleAutoSave(); scheduleTermsAutoSave(); });
document.addEventListener('compositionstart', () => { settingsComposing = true; });
document.addEventListener('compositionend', () => { settingsComposing = false; scheduleAutoSave(); scheduleTermsAutoSave(); });

let leavingSettings: Promise<void> | null = null;
function leaveSettings() {
    if (settingsClosing) return Promise.resolve();
    if (leavingSettings) return leavingSettings;
    leavingSettings = finishLeavingSettings().finally(() => { leavingSettings = null; });
    return leavingSettings;
}

async function finishLeavingSettings() {
    await stopRecording();
    if (nativeEditorSession?.field.closest('#termRows')) {
        try { await commitNativeEditor(); }
        catch (error) { showTermSaveFailure((error as Error).message); return; }
    }
    while (settingsInitialized && termsDirty && !termsSaveFailed) await saveLiteTerms();
    if (termsDirty && termsSaveFailed) {
        if (activePage !== 'glossary') showLitePage('glossary');
        return;
    }
    try { while (settingsInitialized && !configSaveFailed && (dirty || saving || nativeEditorSession)) await saveConfig(); }
    catch {
        if (!showsConfigSave(activePage)) showLitePage('incoming');
        return;
    }
    if (configSaveFailed && dirty) {
        if (!showsConfigSave(activePage)) showLitePage('incoming');
        return;
    }
    if (!inGame) { window.close(); return; }
    settingsClosing = true;
    document.title = 'DLTSETTINGS:close' + windowLoadSuffix();
}

bind('saveLite', () => saveConfig().catch(() => {}));
bindTermsPreview(() => ({bilingual: current.bilingualNames !== false, nameStyle: current.chineseNameStyle === 'legacy' ? 'legacy' : 'current'}));
bind('closeLite', leaveSettings);
bind('reloadLiteConfig', async () => {
    const draft = JSON.stringify(settingsValues());
    const key = input('llmKey').value;
    const settings = await api('config');
    if (draft !== JSON.stringify(settingsValues()) || key !== input('llmKey').value || saving) return;
    clearTimeout(saveTimer);
    dirty = configSaveFailed = false;
    input('llmKey').value = '';
    loadConfigFields(settings);
    setConfigSaveStatus('clean', '已重新读取上次保存的收发设置。');
    publishSettingsState('ready');
});
bind('saveTerms', async () => {
    try { await commitNativeEditor(); }
    catch (error) { showTermSaveFailure((error as Error).message); return; }
    await saveLiteTerms(true);
});
document.addEventListener('keydown', event => {
    if (!inGame || event.key !== 'Escape') return;
    event.preventDefault();
    event.stopPropagation();
    if (event.repeat || leavingSettings || settingsClosing) return;
    if (nativeEditorSession) void cancelNativeEditor();
    else if (recordingActive) void stopRecording();
    else void leaveSettings().catch(error => notice(error.message, true));
});
bind('discardTermsDraft', async () => {
    clearTimeout(termsSaveTimer);
    if (termsSaveInFlight) return;
    await cancelNativeEditor();
    terms = clone(savedTerms);
    termsDirty = false;
    termsSaveFailed = false;
    $('termConflicts').hidden = true;
    drawTerms();
    setSaveBadge('terms', 'clean');
    setTermSaveStatus('已恢复到上次保存的词库。');
    publishSettingsState('ready');
});

bind('pasteLiteKey', async () => {
    const result = await api('settings/paste-secret', 'POST', {field: 'llmKey'});
    input('llmKey').value = result.value;
    markConfigDraft();
});

let updateTimer: ReturnType<typeof setTimeout> | undefined;
let updateBusy = false, updateSequence = 0;
let displayedUpdateVersion: string | undefined;
function scheduleLiteUpdate(delay: number) {
    clearTimeout(updateTimer);
    updateTimer = setTimeout(refreshLiteUpdate, delay);
}
async function refreshLiteUpdate() {
    if (settingsClosing || updateBusy) return;
    const sequence = updateSequence;
    try {
        const view = await api('updates');
        if (sequence === updateSequence) renderUpdate(view);
    } catch { if (sequence === updateSequence) scheduleLiteUpdate(3000); }
}
function renderUpdate(view: QueuedUpdateView & {currentVersion: string; version?: string; available: boolean; checkError?: string; lastChecked?: string; publishedVersion?: string; downloadError?: string; automatic?: boolean; exitReminderEnabled?: boolean; mirrorAvailable?: boolean; mirrorVersion?: string}) {
    displayedUpdateVersion = view.version;
    $('installedLiteVersion').textContent = view.currentVersion;
    let status = '尚未检查更新';
    if (view.available) status = '可更新到精简版 ' + view.version;
    else if (view.mirrorAvailable) status = '网盘文件夹标记新版 ' + view.mirrorVersion;
    else if (view.publishedVersion) status = '已发布精简版 ' + view.publishedVersion + '，暂无可用更新。';
    else if (view.checkError) status = '在线版本暂无法确认。';
    else if (view.lastChecked) status = '在线渠道暂无精简版安装包。';
    $('releaseState').textContent = updateProgressText(view, inGame) || status;
    $('liteUpdateError').textContent = [view.checkError, view.downloadError].filter(Boolean).join(' ');
    if (typeof view.automatic === 'boolean') input('liteAutomaticUpdate').checked = view.automatic;
    if (typeof view.exitReminderEnabled === 'boolean') input('liteExitReminder').checked = view.exitReminderEnabled;
    const queued = queuedUpdateActive(view), downloading = updateDownloadActive(view);
    $('openUpdate').hidden = queued || downloading || (!inGame && view.download === 'ready');
    $('cancelLiteUpdate').hidden = !queued && !downloading;
    $('installLiteUpdate').hidden = view.download !== 'ready' || inGame || queued || view.queue?.state === 'launched';
    $('updateBadge').hidden = !view.available && !view.mirrorAvailable;
    scheduleLiteUpdate(queued || downloading ? 750 : 30000);
}
async function liteUpdateAction(action: string, data?: unknown) {
    if (updateBusy) return false;
    updateBusy = true;
    updateSequence++;
    if (action === 'check' || action === 'download') {
        $('liteUpdateError').textContent = '';
        $('releaseState').textContent = action === 'check' ? '正在检查精简版更新…' : '正在检查更新并选择下载源…';
    }
    try {
        const view = await api('updates/' + action, 'POST', data);
        if (typeof view.currentVersion === 'string') renderUpdate(view);
        else if (action === 'install') $('releaseState').textContent = '已打开校验通过的安装器。';
        return true;
    } catch (error) {
        if (action === 'check' || action === 'download') $('releaseState').textContent = '更新操作未完成。';
        $('liteUpdateError').textContent = (error as Error).message;
        scheduleLiteUpdate(30000);
        return false;
    } finally { updateBusy = false; }
}
bind('checkUpdates', () => liteUpdateAction('check'));
if (inGame) {
    $('openUpdate').textContent = '更新（退出游戏后安装）';
    $('cancelLiteUpdate').textContent = '取消更新';
    $('liteUpdateHelp').textContent = '可继续游戏。优先从 GitHub 或 CNB 下载增补包，必要时改用完整包。退出游戏后在后台自动安装，失败时会提示你处理。';
}
bind('openUpdate', () => inGame ? liteUpdateAction('queue', {version: displayedUpdateVersion}) : liteUpdateAction('download'));
bind('cancelLiteUpdate', () => liteUpdateAction('cancel'));
bind('installLiteUpdate', () => {
    if (!inGame && window.confirm('确认打开已校验的精简版安装器？请先退出 Deadlock。')) return liteUpdateAction('install');
});
for (const [id, source] of [['liteUpdateQuark', 'quark'], ['liteUpdateBaidu', 'baidu'], ['liteUpdateGitHub', 'github'], ['liteUpdateCnb', 'cnb']]) {
    bind(id, async () => {
        const status = $('liteUpdateLinkStatus');
        status.textContent = '';
        try {
            await api('updates/open/' + source, 'POST');
            status.textContent = '已在系统浏览器打开。';
        } catch (error) { status.textContent = (error as Error).message; }
    });
}
for (const [id, action] of [['liteAutomaticUpdate', 'automatic'], ['liteExitReminder', 'exit-reminder']]) {
    input(id).addEventListener('change', async event => {
        const field = event.currentTarget as HTMLInputElement, enabled = field.checked;
        field.disabled = true;
        try { if (!await liteUpdateAction(action, {enabled})) field.checked = !enabled; }
        finally { field.disabled = false; }
    });
}
bind('bilibili', () => api('community/bilibili', 'POST'));
bind('github', () => api('community/github', 'POST'));
const exportDiagnosticsButton = $<HTMLButtonElement>('exportLiteDiagnostics');
const exportDiagnosticsStatus = $('liteDiagnosticsStatus');
exportDiagnosticsButton.addEventListener('click', async () => {
    if (exportDiagnosticsButton.disabled) return;
    exportDiagnosticsButton.disabled = true;
    exportDiagnosticsStatus.classList.remove('error');
    exportDiagnosticsStatus.textContent = '正在打包诊断日志…';
    try {
        const result = await api('diagnostics/export', 'POST', {});
        if (typeof result.file !== 'string' || !result.file.trim()) throw new Error('Missing export path');
        exportDiagnosticsStatus.textContent = '诊断包已保存到 ' + result.file;
    } catch (error) {
        exportDiagnosticsStatus.classList.add('error');
        if (error instanceof ApiError && (error.status === 401 || error.status === 403)) {
            exportDiagnosticsStatus.textContent = '设置会话校验失败。请通过游戏内翻译设置或 Settings.cmd 重新打开后重试。';
        } else {
            exportDiagnosticsStatus.textContent = '未能确认导出成功。请检查后台连接和日志目录写入权限，再点击重试。';
        }
    } finally {
        exportDiagnosticsButton.disabled = false;
    }
});

const pages = Array.from(document.querySelectorAll<HTMLButtonElement>('[data-lite-page]'));
function showsConfigSave(page: string) {
    return page === 'incoming' || page === 'outgoing' || page === 'glossary';
}

function showLitePage(page: string) {
    activePage = page;
    const configPage = showsConfigSave(page);
    $('freeChatPanel').hidden = !configPage;
    $('configSaveBadge').hidden = $('configSavePanel').hidden = $('saveLite').hidden = !configPage;
    $('termsSaveBadge').hidden = page !== 'glossary';
    for (const entry of pages) {
        const active = entry.dataset.litePage === page;
        entry.classList.toggle('active', active);
        $(entry.dataset.litePage!).hidden = !active;
        if (active) $('pageTitle').textContent = entry.textContent;
    }
    $('contentScroll').scrollTop = 0;
    refreshVisibility();
}
bind('updateBadge', () => pages.find(button => button.dataset.litePage === 'author')?.click());
for (const button of pages) button.addEventListener('click', async () => {
    try {
        await commitNativeEditor();
        if (activePage === 'outgoing' && button.dataset.litePage !== 'outgoing') await stopRecording();
        showLitePage(button.dataset.litePage!);
        if (activePage === 'author') await refreshLiteUpdate();
    } catch (error) { notice((error as Error).message, true); }
});

function loadConfigFields(settings: {settings: Record<string, unknown>; revision: string; hasLlmKey: boolean}) {
    loadSourcePreferences(settings.settings.disabledTermSources);
    current = {modelOnly:false,myMemoryChat:false,quickNoThinking:true,codexEnabled:false,codexModel:'',codexHotkey:'LAlt+Space',codexFallbackLlm:false,outgoingTermHints:true,outgoingTermHintDisplay:'bilingual',outgoingTermHintModifier:'LAlt',heroNameCorrection: true, ...settings.settings};
    settingsRevision = settings.revision;
    for (const key of fields) {
        const element = input(key);
        if (key === 'outgoingDisplayMode') element.checked = current[key] === 'bilingual';
        else if (element.type === 'checkbox') element.checked = Boolean(current[key]);
        else element.value = String(current[key] ?? '');
    }
    input('llmKey').placeholder = settings.hasLlmKey ? '已保存 · 留空保持不变' : '填写密钥';
    syncSendOptions(input('outgoingHotkey').value);
    syncCodexOptions(input('codexHotkey').value);
    displaySendKey();
    refreshVisibility();
}

void Promise.all([api('config'), api('terms'), api('languages'), api('updates')]).then(([settings, glossary, languages, update]) => {
    for (const direction of ['incoming', 'outgoing']) {
        const select = $<HTMLSelectElement>(direction + 'TargetLanguage');
        for (const language of languages) select.add(new Option(language.name, language.id));
        select.add(new Option('自定义语言', 'custom'));
    }
    loadConfigFields(settings);
    terms = glossary.items;
    termsTag = glossary.tag;
    savedTerms = clone(terms);
    drawTerms();
    renderUpdate(update);
    if (update.available) notice('同频精简版 ' + update.version + ' 已发布，在「作者信息」查看。');
    $('connection').textContent = '后台已连接';
    settingsInitialized = true;
    setConfigSaveStatus('clean', '收发设置已从本机读取。');
    setSaveBadge('terms', 'clean');
    setTermSaveStatus('词库已从本机读取。');
    publishSettingsState('ready');
    window.DltFirstSetup?.('lite', page => {
        if (settingsClosing || page === activePage) return;
        if (activePage === 'outgoing' && recordingActive) void stopRecording();
        showLitePage(page);
    });
    window.addEventListener('pagehide', () => clearTimeout(updateTimer), {once:true});
}).catch(error => {
    $('connection').textContent = '设置未加载';
    setConfigSaveStatus('unavailable', '无法读取当前设置。' + error.message + ' 可重新打开设置再试。');
    setSaveBadge('terms', 'unavailable');
    setTermSaveStatus('设置页未能读取词库，请重新打开设置。', true);
    publishSettingsState('error');
});
