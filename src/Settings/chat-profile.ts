// Shared by the full and Lite settings pages. Presets only change the selected
// shortcut profile. Service switches remain independently editable.
function refreshChatProfile() {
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
