// Shared by the full and Lite settings pages. Only the explicit preset changes
// multiple fields. The user's per-feature engine choices remain in the draft.
function refreshChatProfile() {
    const read = (id: string) => $<HTMLInputElement>(id);
    const only = read('modelOnly').checked;
    const enter = read('outgoingHotkey').value.trim().toLowerCase() === 'enter';
    const en = read('outgoingTargetLanguage').value === 'en';
    const precise = read('codexEnabled').checked;
    const active = only && enter;
    $('chatPrecisionOptions').hidden = !active;
    $('codexDetails').hidden = !active || !precise;
    $('chatModeSummary').textContent = !enter
        ? '按发送快捷键翻译，普通 Enter 由游戏处理。'
        : (only ? 'Enter 用大模型 API 快译。' : 'Enter 使用当前发送引擎。') +
          (only && precise && en ? 'Ctrl＋Enter 用 Codex 精翻中文，失败时尝试已配置的 API。'
              : 'Ctrl＋Enter 与 Enter 使用同一引擎。') +
          'Shift＋Enter 交给游戏处理。输入法选词时暂停拦截。';
    $('codexTargetHint').hidden = en;
    for (const key of ['mode', 'outgoingMode', 'buildTextMode', 'outgoingFallbackFast']) {
        const control = document.getElementById(key);
        if (!control) continue;
        const row = control.closest('label');
        if (row) row.hidden = only;
    }
    for (const el of Array.from(document.querySelectorAll<HTMLElement>('[data-api-only]'))) el.hidden = !only;
    const standard = document.getElementById('standardProviders');
    if (standard) standard.hidden = only;
}

function setupChatProfile(setHotkey: (value: string) => void, refresh: () => void) {
    const read = (id: string) => $<HTMLInputElement>(id);
    async function preset(quick: boolean) {
        await stopRecording();
        read('modelOnly').checked = quick;
        read('codexEnabled').checked = quick;
        if (quick) read('quickNoThinking').checked = true;
        setHotkey(quick ? 'Enter' : 'LAlt+Space');
        refreshChatProfile();
        refresh();
        notice(quick
            ? '已选择 Enter 快译。请确认发送翻译已开启，并在翻译服务中配置 API 密钥。'
            : '已恢复左 Alt＋空格和之前的翻译引擎设置。');
    }
    bind('chatEnterPreset', () => preset(true));
    bind('chatStandardPreset', () => preset(false));
    for (const id of ['modelOnly', 'codexEnabled', 'outgoingHotkey', 'outgoingTargetLanguage']) {
        $(id).addEventListener('change', () => { refreshChatProfile(); refresh(); });
    }
    bind('checkCodex', async () => {
        const status = $('codexStatus');
        status.textContent = '正在查找本机 Codex…';
        try {
            const result = await api('codex/status');
            status.textContent = result.available
                ? '已找到 Codex CLI。检测只检查程序文件，未验证账号或调用模型。'
                : '未找到 Codex CLI。请安装后重新检测。精翻暂时使用 API。';
        } catch {
            status.textContent = '无法连接本地后台，请确认同频正在运行。';
        }
    });
}
