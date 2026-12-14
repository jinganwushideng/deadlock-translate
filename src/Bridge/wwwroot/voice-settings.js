(() => {
    const card = document.getElementById('teammateVoiceCard');
    const find = id => document.getElementById(id);
    const form = find('voiceForm');
    const apiMode = find('voiceApiMode');
    const apiProvider = find('voiceApiProvider');
    const apiOutput = find('voiceApiOutput');
    const apiKey = find('voiceApiKey');
    const apiFallback = find('voiceApiLocalFallback');
    const apiFields = ['apiMode', 'apiProvider', 'apiOutput', 'apiEndpoint', 'apiModel', 'apiRegion', 'apiWorkspace'];
    const apiId = name => 'voice' + name[0].toUpperCase() + name.slice(1);
    const cloudSelected = () => apiMode.value !== 'local' && !!apiMode.value;
    const deepSeekSelected = () => {
        if (apiProvider.value !== 'custom') return false;
        try {
            const url = new URL(find('voiceApiEndpoint').value.trim());
            return url.origin === 'https://api.deepseek.com' && url.pathname === '/v1/tools/asr' &&
                !url.search && !url.hash && !url.username && !url.password;
        } catch { return false; }
    };
    const model = find('voiceModel');
    const backend = find('voiceBackend');
    const draftSwitch = find('voiceLightweightDraft');
    const draftDownload = find('voiceDraftDownload');
    const draftStatus = find('voiceDraftStatus');
    const draftModel = 'base-q5_1';
    const cudaDownload = find('voiceCudaDownload');
    const cudaCancel = find('voiceCudaCancel');
    const cudaProgress = find('voiceCudaProgress');
    const enabledSwitch = find('voiceEnabled');
    const testSwitch = find('voiceTestMode');
    const saveButton = find('voiceSave');
    const note = find('voiceStatus');
    const captureNote = find('voiceCaptureStatus');
    const compatibilityNotice = find('voiceCompatibilityNotice');
    const field = id => find(id).value;
    let loaded = false;
    let saving = false;
    let busy = false;
    let edited = false;
    let editRevision = 0;
    let saveRevision = 0;
    let pendingMessage = '';
    let errorMessage = '';
    let connectionError = '';
    let cudaPending = false;
    let cudaError = '';
    let modelOptionsKey = '';
    let info;
    const compatibilityPending = () => info?.capture?.mode === 'output-device' && !info.settings.compatibilityCapture;
    const teammateVoiceEnabled = () => info?.settings.enabled === true && !compatibilityPending();
    const states = {
        off: '已关闭', switching: '本次语音输入结束后切换至 API', waiting: '等待进入对局', loading: '正在加载并预热模型',
        ready: '已就绪 · 队友发言时识别', unavailable: '语音组件不可用', error: '语音组件需要检查'
    };
    const deviceNames = { cuda: 'CUDA', vulkan: 'Vulkan GPU', cpu: 'CPU' };
    async function request(path, method = 'GET', data) {
        const reply = await fetch('/api/voice' + path, {
            method, credentials: 'same-origin',
            headers: { 'X-DLT-Request': '1', 'Content-Type': 'application/json' },
            body: data === undefined ? undefined : JSON.stringify(data)
        });
        if (!reply.ok) throw new Error((await reply.json().catch(() => ({}))).error || '无法访问语音设置');
        return reply.status === 202 || reply.status === 204 || path === '/cancel-download' ? null : reply.json();
    }
    function refreshCuda() {
        const cuda = info?.cuda;
        const active = !!cuda?.phase;
        const missing = info?.supported && cuda?.availability === 'missing';
        find('voiceCuda').hidden = backend.value !== 'cuda';
        cudaDownload.hidden = !missing || active;
        cudaDownload.disabled = cudaPending;
        cudaCancel.hidden = !active;
        cudaCancel.disabled = cudaPending;
        cudaProgress.hidden = !active;
        if (cuda?.phase === 'downloading') {
            cudaProgress.max = cuda.total;
            cudaProgress.value = cuda.received;
        } else cudaProgress.removeAttribute('value');
        const states = {
            missing: `缺少 cuBLAS · 从 NVIDIA 下载约 ${Math.round((cuda?.total || 0) / 1000000)} MB`,
            driver: '当前 NVIDIA 显卡或驱动无法使用 CUDA 13，可使用 Vulkan GPU',
            ready: info?.settings.backend === 'cuda' ? 'CUDA 组件已就绪' : 'CUDA 组件已就绪 · 保存语音设置后启用',
            unavailable: '无法检测 CUDA 组件，可使用 Vulkan GPU'
        };
        const status = cuda?.phase === 'verifying' ? '正在校验并安装 CUDA 组件…' :
            active ? `正在下载 CUDA 组件 · ${Math.floor(cuda.received / 1000000)} / ${Math.round(cuda.total / 1000000)} MB` :
            cudaError || cuda?.error || states[cuda?.availability] || '正在检测 CUDA 组件…';
        find('voiceCudaStatus').textContent = info?.supported ? status : states.unavailable;
    }
    function refreshCapture() {
        const capture = info?.capture;
        captureNote.hidden = !capture || !!connectionError;
        compatibilityNotice.hidden = capture?.mode !== 'output-device' || !!connectionError;
        if (!capture) return;
        if (capture.mode === 'output-device') {
            captureNote.textContent = teammateVoiceEnabled()
                ? '当前使用兼容采集，自动跟随 Deadlock 的输出设备。'
                : '已自动选择兼容采集。点击「启用队友语音」即可使用。';
            return;
        }
        const build = capture.windowsBuild;
        switch (capture.issue) {
            case 'windows-build-too-old':
                captureNote.textContent = `检测到 Windows 构建号 ${build}。按进程采集需要 ${capture.minimumBuild} 或以上。当前系统不支持队友语音采集。`;
                break;
            case 'voice-worker-missing':
                captureNote.textContent = '系统支持采集，但安装目录缺少语音组件。请使用完整版安装器检查并修复。';
                break;
            case 'windows-required':
                captureNote.textContent = '队友语音需要 Windows 的进程音频采集功能。';
                break;
            default:
                captureNote.textContent = `检测到 Windows 构建号 ${build}，系统支持按进程采集游戏音频。`;
        }
    }
    function refreshControls() {
        const cloud = cloudSelected();
        const sharedDeepSeek = apiMode.value === 'deepseek';
        const deepSeek = cloud && !sharedDeepSeek && deepSeekSelected();
        find('voiceApiConnection').hidden = sharedDeepSeek;
        const keyStatus = find('voiceDeepSeekStatus');
        keyStatus.hidden = !sharedDeepSeek;
        if (sharedDeepSeek) keyStatus.textContent = info?.deepSeekChatConfigured
            ? '复用聊天翻译的 DeepSeek 密钥。自动识别语种，按片转写后由同频翻译。'
            : '请先在「翻译服务」中配置 DeepSeek 官方聊天接口并保存 API 密钥。';
        if (deepSeek) {
            apiMode.value = 'sliced';
            apiOutput.value = 'transcript';
        }
        apiMode.querySelector('option[value="realtime"]').disabled = deepSeek;
        apiOutput.querySelector('option[value="direct"]').disabled = deepSeek;
        find('voiceApiModel').closest('label').hidden = deepSeek;
        find('voiceLanguage').closest('label').hidden = deepSeek || sharedDeepSeek;
        const customApi = apiProvider.value === 'custom';
        find('voiceApiControls').hidden = !cloud;
        find('voiceApiBailian').hidden = customApi;
        find('voiceApiCustom').hidden = !customApi;
        find('voiceLocalControls').hidden = cloud && !apiFallback.checked && !info?.dictationUsesLocalModel;
        const translation = find('voiceTranslation');
        const transcriptOnly = translation.querySelector('option[value="none"]');
        transcriptOnly.disabled = cloud;
        if (cloud && translation.value === 'none') translation.value = 'fast';
        find('voiceTranslationRow').hidden = cloud && !sharedDeepSeek && apiOutput.value === 'direct' && !apiFallback.checked;
        find('voiceApiProtocol').textContent = deepSeek
            ? '已识别 DeepSeek 语音识别接口。它会自动识别语言，分片返回转写，由同频翻译。'
            : apiMode.value === 'realtime' ? '适用于百炼实时 JSON 事件协议。填入完整 WSS 地址。'
                : '填入完整 HTTPS 地址。支持兼容 /chat/completions 的音频接口，以及 DeepSeek 官方 /v1/tools/asr。';
        find('voiceApiEndpoint').placeholder = apiMode.value === 'realtime'
            ? 'wss://example.com/api-ws/v1/realtime' : 'https://example.com/v1/chat/completions';
        const custom = model.value === 'custom';
        const download = info?.download;
        const installed = info?.models.find(item => item.id === model.value)?.installed;
        find('voiceCustomRow').hidden = !custom;
        const wantsDraft = draftSwitch.checked;
        const baseInstalled = info?.models.find(item => item.id === draftModel)?.installed;
        draftDownload.hidden = !wantsDraft || model.value === draftModel || baseInstalled && info?.draftMode !== 'fallback';
        draftDownload.disabled = busy || saving || !!download?.active;
        draftDownload.textContent = baseInstalled ? '重新下载 Base 草稿模型' : '下载 Base 草稿模型（60 MB）';
        find('voiceDownloadRow').hidden = custom && draftDownload.hidden;
        find('voiceDownloadActions').hidden = custom && draftDownload.hidden && !download?.active;
        find('voiceDownload').hidden = custom;
        draftStatus.hidden = !wantsDraft;
        if (wantsDraft) {
            draftStatus.textContent = download?.active && download.model === draftModel ? '正在下载 Base 草稿模型…' :
                !edited && model.value === draftModel && info?.draftMode === 'fallback' ? '设备较忙，当前显示 Base 的完整识别结果。' :
                model.value === draftModel ? '草稿和最终字幕共用所选的 Base 模型。' :
                !baseInstalled ? '下载 Base 后在下一局出草稿，最终字幕仍由所选模型校正。' :
                edited ? '保存后启用 Base 草稿，最终字幕由所选模型校正。' :
                info?.draftMode === 'base' ? 'Base 草稿已生效，最终字幕由所选模型校正。' :
                info?.draftMode === 'fallback' ? '当前由所选模型出字幕。Base 草稿将在下次进入对局时重新检查。' :
                '进入对局后预热 Base 草稿模型。';
        }
        find('voiceApiClear').disabled = saving || !info?.hasApiKey;
        const blocked = info?.supported === false;
        enabledSwitch.disabled = saving || !loaded || !!connectionError ||
            (blocked && !compatibilityPending() && !teammateVoiceEnabled());
        testSwitch.disabled = saving || !loaded || !!connectionError || (blocked && !info.settings.testMode);
        saveButton.disabled = saving || !loaded;
        enabledSwitch.setAttribute('aria-checked', String(teammateVoiceEnabled()));
        testSwitch.setAttribute('aria-checked', String(info?.settings.testMode === true));
        find('voiceDownload').disabled = busy || !!download?.active;
        find('voiceDownload').textContent = installed ? '重新下载' : '下载所选模型';
        find('voiceCancel').hidden = !download?.active;
        find('voiceProgress').hidden = !download?.active;
        if (download?.active) {
            find('voiceProgress').max = download.total;
            find('voiceProgress').value = download.received;
        }
        const device = deviceNames[info?.activeBackend];
        const fallback = device && info.settings.backend !== info.activeBackend ? 'CUDA 不可用 · ' : '';
        const runtimeStatus = info?.activeBackend === 'api' && info.status === 'ready' ? '已就绪 · 队友开麦时调用语音 API' :
            info?.activeBackend === 'api' && info.status === 'loading' ? '正在启动游戏音频采集' :
            device && info.status === 'loading' ? `${fallback}正在用 ${device} 加载模型` :
            device && info.status === 'ready' ? `${fallback}已就绪 · 使用 ${device} 识别队友语音` : states[info?.status];
        const waitingForIncoming = teammateVoiceEnabled() && info.incomingEnabled === false;
        const waitingForSignal = info?.status === 'ready' && info.waitingForVoiceSignal;
        let statusMessage = info ? runtimeStatus || '等待后台' : '正在读取语音设置…';
        if (waitingForSignal) statusMessage = '采集组件已就绪 · 等待游戏提供队友发言状态';
        if (info?.capture?.waitingForGameOutput) statusMessage = '兼容采集 · 正在查找 Deadlock 的音频输出设备';
        if (waitingForIncoming) statusMessage = '请先开启接收翻译';
        if (info?.problem) statusMessage = info.problem;
        if (blocked) statusMessage = compatibilityPending() ? '已关闭' : '队友语音不可用';
        note.textContent = pendingMessage || connectionError || errorMessage || download?.error || statusMessage;
        refreshCapture();
        refreshCuda();
    }
    function render(data) {
        info = data;
        const selected = edited ? model.value : data.settings.model;
        const labels = { 'base-q5_1': '较轻量', 'small-q5_1': '短句均衡', 'medium-q5_0': '较大', 'large-v3-turbo-q5_0': '较大' };
        const key = data.models.map(item => item.id + ':' + item.installed).join('|');
        if (key !== modelOptionsKey) {
            modelOptionsKey = key;
            model.replaceChildren();
            for (const item of data.models) {
                const size = Math.round(item.bytes / 1000000);
                model.add(new Option(item.name + ' · ' + labels[item.id] + ' · ' + size + ' MB' + (item.installed ? ' · 已下载' : ''), item.id));
            }
            model.add(new Option('自选本地 .bin', 'custom'));
        }
        model.value = selected;
        apiKey.placeholder = data.hasApiKey ? '已保存 · 留空保持' : '尚未配置';
        if (!edited) {
            draftSwitch.checked = data.settings.lightweightDraft === true;
            const defaults = {apiMode: 'local', apiProvider: 'bailian', apiOutput: 'transcript', apiRegion: 'beijing'};
            for (const name of apiFields) find(apiId(name)).value = data.settings[name] ?? defaults[name] ?? '';
            apiFallback.checked = data.settings.apiLocalFallback === true;
            for (const [id, property] of [['voiceBackend', 'backend'], ['voiceLanguage', 'language'], ['voiceTranslation', 'translation']])
                find(id).value = data.settings[property];
            if (document.activeElement !== find('voiceCustomPath')) find('voiceCustomPath').value = data.settings.customPath;
        }
        loaded = true;
        form.hidden = false;
        refreshControls();
    }
    async function refresh() {
        if (busy || saving || !card.getClientRects().length) return;
        busy = true;
        const revision = saveRevision;
        try {
            const data = await request(backend.value === 'cuda' && (!cloudSelected() || apiFallback.checked) ? '?checkCuda=true' : '');
            if (revision === saveRevision && !saving) {
                connectionError = '';
                render(data);
            }
        }
        catch (error) { if (revision === saveRevision && !saving) connectionError = error.message; }
        finally { busy = false; refreshControls(); }
    }
    function markDraft() {
        edited = true;
        editRevision++;
        refreshControls();
    }
    form.addEventListener('input', markDraft);
    form.addEventListener('change', markDraft);
    backend.addEventListener('change', () => { cudaError = ''; void refresh(); });
    async function save(data, keepDraft, message) {
        if (!loaded || saving) return;
        saving = true;
        saveRevision++;
        const submittedEdit = editRevision;
        pendingMessage = message;
        errorMessage = '';
        refreshControls();
        try {
            const updated = await request('', 'PATCH', data);
            connectionError = '';
            if (!keepDraft && submittedEdit === editRevision) edited = false;
            if (data.apiKey !== undefined && apiKey.value === data.apiKey) apiKey.value = '';
            if (data.clearApiKey) apiKey.value = '';
            render(updated);
        } catch (error) { errorMessage = error.message; }
        finally { saving = false; pendingMessage = ''; refreshControls(); }
    }
    enabledSwitch.addEventListener('click', () => {
        const enabled = !teammateVoiceEnabled();
        const update = enabled && compatibilityPending() ? { enabled, compatibilityCapture: true } : { enabled };
        void save(update, true, enabled ? '正在开启队友语音…' : '正在关闭队友语音…');
    });
    testSwitch.addEventListener('click', () => {
        const testMode = info?.settings.testMode !== true;
        void save({ testMode }, true, testMode ? '正在开启语音测试…' : '正在关闭语音测试…');
    });
    function savePreferences() {
        void save({
            model: model.value, customPath: field('voiceCustomPath'),
            backend: field('voiceBackend'), language: field('voiceLanguage'), translation: field('voiceTranslation'),
            lightweightDraft: draftSwitch.checked,
            ...Object.fromEntries(apiFields.map(name => [name, field(apiId(name))])),
            ...(apiMode.value === 'deepseek' ? {} : { apiKey: apiKey.value.trim() }),
            apiLocalFallback: apiFallback.checked
        }, false, '正在保存语音设置…');
    }
    find('voiceApiClear').addEventListener('click', () => void save({ clearApiKey: true }, true, '正在清除语音 API 密钥…'));
    saveButton.addEventListener('click', savePreferences);
    form.addEventListener('submit', event => { event.preventDefault(); savePreferences(); });
    async function downloadModel(id) {
        if (info?.download.active || !id || id === 'custom') return;
        try {
            await request('/download', 'POST', { model: id, mirror: field('voiceMirror') });
            await refresh();
        } catch (error) { note.textContent = error.message; }
    }
    find('voiceDownload').addEventListener('click', () => void downloadModel(model.value));
    draftDownload.addEventListener('click', () => void downloadModel(draftModel));
    find('voiceCancel').addEventListener('click', async () => {
        try { await request('/cancel-download', 'POST'); await refresh(); }
        catch (error) { note.textContent = error.message; }
    });
    async function cudaAction(path) {
        if (cudaPending) return;
        cudaPending = true;
        cudaError = '';
        refreshCuda();
        try {
            await request(path, 'POST');
            await refresh();
        } catch (error) { cudaError = error.message; }
        finally { cudaPending = false; refreshCuda(); }
    }
    cudaDownload.addEventListener('click', () => void cudaAction('/cuda/download'));
    cudaCancel.addEventListener('click', () => void cudaAction('/cuda/cancel'));
    const matrix = document.createElement('details');
    const summary = document.createElement('summary');
    summary.textContent = '查看模型与设备实测';
    matrix.append(summary);
    find('voiceBenchmark').append(matrix);
    matrix.addEventListener('toggle', async () => {
        if (!matrix.open || matrix.querySelector('table')) return;
        try {
            const data = await fetch('/voice-benchmark.json').then(reply => {
                if (!reply.ok) throw new Error();
                return reply.json();
            });
            const table = document.createElement('table');
            const addRow = (cells, heading = false) => {
                const row = table.insertRow();
                for (const value of cells) {
                    const cell = document.createElement(heading ? 'th' : 'td');
                    if (heading) cell.scope = 'col';
                    cell.textContent = value;
                    row.append(cell);
                }
            };
            const note = document.createElement('p');
            note.className = 'hint';
            note.textContent = data.hardware + '。合成中英短句的识别中位数，单位为秒。CUDA 13 需 NVIDIA CUDA Toolkit。';
            addRow(['模型', 'CPU', 'CUDA 13', 'Vulkan', '样本观察'], true);
            const seconds = value => value === null ? '整批超时' : value.toFixed(2);
            for (const item of data.models)
                addRow([item.name, seconds(item.seconds.cpu), seconds(item.seconds.cuda), seconds(item.seconds.vulkan), item.note]);
            matrix.append(note, table);
        } catch {
            const error = document.createElement('p');
            error.textContent = '暂时无法读取实测数据。';
            matrix.append(error);
        }
    });
    setInterval(refresh, 2000);
    refresh();
})();
