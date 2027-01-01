// Shared by the full and Lite settings pages. Presets only change the selected
// shortcut profile. Service switches remain independently editable.
function refreshChatProfile() {
    refreshFreeChat();
    const read = (id: string) => $<HTMLInputElement>(id);
    const codex = read('codexEnabled').checked;
    const fallback = read('codexFallbackLlm').checked;
    const outgoing = read('outgoingHotkey').value.trim() || 'LAlt+Space';
    const codexHotkey = read('codexHotkey').value.trim() || 'LAlt+Space';
    $('chatModeSummary').textContent = codex
        ? `Codex CLI 使用 ${codexHotkey}，优先于普通发送 ${outgoing}。目标语言跟随发送设置。` +
          (fallback ? 'CLI 失败时回退已配置的大模型。' : 'CLI 失败时保留原文并报错。')
        : `普通发送使用 ${outgoing}。Codex CLI 未启用。`;
}

function setupChatProfile(setHotkey: (value: string) => void, setCodexHotkey: (value: string) => void, refresh: () => void) {
    const read = (id: string) => $<HTMLInputElement>(id);
    async function preset(codex: boolean) {
        await stopRecording();
        if (codex) {
            read('codexEnabled').checked = true;
            setCodexHotkey('LAlt+Space');
            notice('已选择 Codex CLI 翻译。默认快捷键为左 Alt＋空格，目标语言跟随发送设置。');
        } else {
            read('codexEnabled').checked = false;
            setHotkey('LAlt+Space');
            notice('已恢复普通发送快捷键，Codex CLI 已关闭。');
        }
        refreshChatProfile();
        refresh();
    }
    bind('chatCodexPreset', () => preset(true));
    bind('chatStandardPreset', () => preset(false));
    for (const id of ['codexEnabled', 'codexFallbackLlm', 'outgoingHotkey', 'codexHotkey', 'outgoingTargetLanguage']) {
        $(id).addEventListener('change', () => { refreshChatProfile(); refresh(); });
    }
    bind('checkCodex', async () => {
        const status = $('codexStatus');
        status.textContent = '正在查找本机 Codex…';
        try {
            const result = await api('codex/status');
            status.textContent = result.available
                ? '已找到 Codex CLI。检测只检查程序文件，未验证账号或调用模型。'
                : '未找到 Codex CLI。请安装后重新检测。';
        } catch {
            status.textContent = '无法连接本地后台，请确认同频正在运行。';
        }
    });
}

function refreshFreeChat() {
    const option = $<HTMLInputElement>('myMemoryChat');
    const modelOnly = $<HTMLInputElement>('modelOnly').checked;
    const azure = document.getElementById('fastProvider') as HTMLSelectElement | null;
    option.disabled = modelOnly || azure?.value === 'azure';
    $('freeChatState').textContent = modelOnly ? '纯 API 模式已暂停免费翻译。'
        : option.disabled ? '已选 Azure。切回 Bing 后才可使用 MyMemory。'
        : option.checked ? '已选择 MyMemory。使用大模型的收发设置不变。关闭此开关可恢复 Bing。'
        : '当前免费聊天使用 Bing。若遇到 HTTP 401/403，可阅读说明后开启备用服务。';
    $('freeChatProbe').hidden = option.disabled || !option.checked;
}

function setupFreeChat(saveChoice: () => Promise<unknown>) {
    let generation = 0;
    for (const id of ['fastProvider','modelOnly','myMemoryChat']) {
        document.getElementById(id)?.addEventListener('change', () => {
            generation++;
            $('freeChatResult').textContent = '';
            refreshFreeChat();
        });
    }
    bind('testMyMemory', async () => {
        const output = $('freeChatResult');
        const run = ++generation;
        output.textContent = '正在试译英文示例句…';
        try {
            await saveChoice();
            if (run !== generation || $('freeChatProbe').hidden) return;
            const result = await api('test','POST',{
                provider:'fast', direction:'incoming', expectedChatProvider:'mymemory',
                text:'The orange bicycle is parked next to the library.'
            });
            if (run === generation) output.textContent = result.translation + ' · ' + result.elapsedMs + ' ms';
        } catch (error) {
            if (run === generation) {
                output.textContent = error instanceof ApiError && error.status === 401
                    ? '设置会话已失效，请重新打开设置页后再试译。'
                    : error instanceof ApiError && error.status === 403
                    ? '后台拒绝了当前页面请求，请重新打开设置页后再试译。'
                    : (error as Error).message;
            }
        }
    });
}
