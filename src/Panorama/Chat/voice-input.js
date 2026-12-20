var voiceDebugStages = {
    'voice-incompatible': '后台与游戏插件的构建不匹配', 'voice-disabled': '队友语音尚未启用或设备不可用',
    'voice-hud-wait': '等待游戏发言信号', 'voice-hud-idle': '等待队友发言',
    'voice-detected': '检测到队友发言', 'voice-stopped': '发言结束 · 等待切段', 'voice-loading': '正在加载识别模型',
    'voice-ready': '识别引擎已就绪', 'voice-capture-start': '正在采集队友音频', 'voice-audio': '已收到游戏音频',
    'voice-preview-start': '正在转写发言', 'voice-preview-ok': '已显示实时转写',
    'voice-queue-merged': '已合并连续音频', 'voice-queue-dropped': '队列已满 · 跳过旧片段',
    'voice-no-audio': '发言结束 · 音频为空或音量过低', 'voice-no-segment': '发言结束 · 未切出可识别的片段',
    'voice-segment': '音频已切段 · 等待识别', 'voice-asr-start': '正在识别队友语音', 'voice-asr-empty': '没有识别出文字',
    'voice-asr-discarded': '片段已跳过 · 麦克风任务优先', 'voice-asr-ok': '转写已完成',
    'voice-asr-expired': '片段已过期 · 识别或排队超时',
    'voice-transcript-only': '转写已完成 · 当前为仅转写', 'voice-same-language': '语种相同 · 显示原文',
    'voice-translate-start': '正在翻译', 'voice-translate-ok': '翻译已完成', 'voice-translate-empty': '翻译服务返回空结果',
    'voice-translate-error': '翻译失败 · 原文可见', 'voice-translate-canceled': '翻译已取消或超时',
    'voice-worker-error': '语音进程已退出 · 查看诊断日志', 'voice-control-error': '语音进程通信异常 · 查看诊断日志',
    'voice-engine-error': '语音模型加载失败', 'voice-capture-error': '游戏音频采集失败', 'voice-asr-error': '本地识别失败'
};
function updateVoiceDebug(value) {
    if (!value) {
        if (valid(state.voiceDebugLabel)) state.voiceDebugLabel.visible = false;
        return;
    }
    if (!valid(state.voiceDebugLabel)) {
        var panel = state.voiceDebugLabel = $.CreatePanel('Label', ROOT, 'DltVoiceDebug');
        panel.hittest = false;
        panel.html = false;
        feedStyle(panel, {horizontalAlign: 'left', verticalAlign: 'top', marginTop: '175px', marginLeft: '24px',
            maxWidth: '390px', width: 'fit-children', padding: '8px 13px', fontSize: '17px', color: '#f8efe0',
            border: '1px solid #527361', borderRadius: '4px', zIndex: '175'});
    }
    var label = state.voiceDebugLabel;
    var devices = { cuda: 'CUDA', vulkan: 'Vulkan', cpu: 'CPU' };
    var device = devices[value.device];
    if (device && value.executionBackend && value.executionBackend !== value.device && devices[value.executionBackend])
        device += ' → 实际 ' + devices[value.executionBackend];
    var details = [device, value.model];
    if (typeof value.audioMs === 'number') details.push((value.audioMs / 1000).toFixed(2) + ' 秒音频');
    if (typeof value.elapsedMs === 'number') details.push(Math.round(value.elapsedMs) + ' ms');
    if (typeof value.levelDb === 'number') details.push(Math.round(value.levelDb) + ' dBFS');
    var speaking = value.speaking && value.stage !== 'voice-detected' ? ' · 队友正在发言' : '';
    updateLabel(label, '语音测试' + speaking + '\n' + (voiceDebugStages[value.stage] || '等待语音状态') +
        '\n' + details.filter(function (item) { return !!item; }).join(' · '));
    label.style.backgroundColor = /(?:error|incompatible)$/.test(value.stage) ? '#552c26f5' : value.speaking ? '#1d472df5' : '#192822e8';
    label.visible = true;
    state.voiceDebugDeadline = Date.now() + 2800;
}
function showDictation(value, results) {
    var wasEnabled = state.dictationEnabled;
    state.dictationEnabled = !!(value && value.enabled);
    state.dictationCanSend = !!(value && value.canSend);
    state.dictationReplyAt = Date.now();
    if (state.dictationEnabled && !wasEnabled) state.nextHeartbeat = 0;
    var failed = (results || []).filter(function (job) { return job.isVoice && job.state === 'failed'; }).pop();
    if (failed && failed.id !== state.dictationFailureId) {
        state.dictationFailureId = failed.id;
        state.dictationFailure = failed.error || '语音消息未发送，原文已保留';
        state.dictationFailureUntil = Date.now() + 4000;
    }
    var content = '';
    if (value && value.id) {
        var states = { starting: '正在开启麦克风', recording: '录音中', finishing: '正在识别尾音', review: '录音已结束' };
        content = (states[value.state] || '语音输入') + ' · ' + (value.channel === 'all' ? '全体' : '队伍');
        if (value.error) content += '\n' + value.error;
        if (value.state === 'recording') content += ' · ' + value.elapsed + ' 秒';
        if (value.text) content += '\n' + value.text;
        if (value.state === 'recording' || value.state === 'review') {
            content += '\n' + value.originalKey + ' 发原文';
            if (value.translateKey) content += '  ·  ' + value.translateKey + ' 翻译发送';
            content += '  ·  Esc 取消';
        }
    } else if (value) content = value.error || (Date.now() < state.dictationFailureUntil ? state.dictationFailure : '');
    if (!content) {
        if (valid(state.dictationLabel)) state.dictationLabel.visible = false;
        return;
    }
    if (!valid(state.dictationLabel)) {
        state.dictationLabel = $.CreatePanel('Label', ROOT, 'DltVoiceInput');
        state.dictationLabel.hittest = false;
        state.dictationLabel.html = false;
        feedStyle(state.dictationLabel, {horizontalAlign: 'center', verticalAlign: 'bottom', marginBottom: '250px',
            maxWidth: '680px', padding: '9px 17px', fontSize: '19px', color: '#f8efe0', textAlign: 'center',
            borderRadius: '4px', zIndex: '180'});
    }
    state.dictationLabel.style.backgroundColor = value.channel === 'all' ? '#713721f5' : '#183448f5';
    updateLabel(state.dictationLabel, content);
    state.dictationLabel.visible = true;
}
