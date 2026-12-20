function nativeInputOpen() {
    try {
        return valid(state.input) && (has(context, 'ChatExpanded') || has(state.rootChat, 'ChatExpanded') || !!(state.input.BHasKeyFocus && state.input.BHasKeyFocus()));
    } catch (_) { return false; }
}
function buildNoticeVisible() {
    var surfaces = [ROOT.__dltBuildText, ROOT.__dltBuildPreview];
    for (var i = 0; i < surfaces.length; i++) {
        var owner = surfaces[i] && surfaces[i].owner;
        if (owner && valid(owner.root) && valid(owner.progress) && owner.progress.visible === true &&
            owner.visible() && !displayHidden(owner.progress)) return true;
    }
    return false;
}
function voiceOwnsToastArea(now) {
    return (state.voiceBusyUntil || 0) > now || state.voiceCards.some(valid);
}
function maintainLocalToast() {
    var panel = state.localToast, layer = state.localToastLayer;
    if (!valid(panel) || !valid(layer) || panel.visible === false) return;
    var now = Date.now(), blocked = voiceOwnsToastArea(now) || buildNoticeVisible();
    var elapsed = Math.max(0, now - (state.toastCheckedAt || now));
    state.toastCheckedAt = now;
    if (blocked && panel.visible) {
        state.toastUntil += elapsed;
        if (state.expenseToast) state.expenseToast.until += elapsed;
    }
    layer.visible = !blocked;
    if (now >= state.toastUntil) panel.visible = false;
}
function showLocalToast(message, details) {
    if (!details && voiceOwnsToastArea(Date.now())) return false;
    var panel = state.localToast;
    if (!valid(panel)) {
        if (Date.now() < (state.nextToastLoad || 0)) return false;
        state.nextToastLoad = Date.now() + 2000;
        var layer = null;
        try {
            layer = $.CreatePanel('Panel', ROOT, 'DltToastViewport');
            layer.hittest = false; layer.hittestchildren = false;
            layer.style.width = '100%'; layer.style.height = '100%';
            layer.style.position = '0px 0px 0px'; layer.style.zIndex = '301';
            if (layer.BLoadLayout('file://{resources}/layout/dlt_toast.xml', false, false) === false)
                throw new Error('Toast layout not loaded');
            panel = layer.FindChildTraverse('DltTranslationToast');
            if (!valid(panel)) throw new Error('Toast panel missing');
            panel.heading = panel.FindChildTraverse('DltToastTitle');
            panel.subtitle = panel.FindChildTraverse('DltToastSubtitle');
            panel.costCaption = panel.FindChildTraverse('DltToastCostCaption');
            panel.costValue = panel.FindChildTraverse('DltToastCostValue');
            panel.balance = panel.FindChildTraverse('DltToastBalance');
            if (![panel.heading, panel.subtitle, panel.costCaption, panel.costValue, panel.balance].every(valid))
                throw new Error('Toast fields missing');
            state.localToastLayer = layer;
            state.localToast = panel;
        } catch (_) {
            if (valid(layer)) layer.DeleteAsync(0);
            audit('toast-load-failed');
            return false;
        }
    }
    panel.SetHasClass('DltToastSimple', !details);
    panel.SetHasClass('DltToastNoBalance', !!(details && details.hideBalance));
    panel.heading.text = message;
    panel.subtitle.text = details ? details.subtitle : '同频翻译';
    if (details) {
        panel.costCaption.text = details.costCaption;
        panel.costValue.text = details.cost;
        panel.balance.text = details.balance;
        panel.balance.SetHasClass('DltToastBalancePending', details.balancePending);
    }
    panel.visible = true;
    state.toastUntil = Date.now() + (details ? 4000 : 2400);
    state.toastCheckedAt = Date.now();
    maintainLocalToast();
    return true;
}
function showExpense(data) {
    if (!data || !Array.isArray(data.items)) return;
    var now = Date.now(), group = state.expenseToast;
    group = !group || now >= group.until ? {tasks:0, builds:0, voice:0, speech:0, incoming:0, outgoing:0, minimum:0, maximum:0, priced:0, missing:0} :
        {tasks:group.tasks, builds:group.builds, voice:group.voice, speech:group.speech, incoming:group.incoming, outgoing:group.outgoing, minimum:group.minimum, maximum:group.maximum, priced:group.priced, missing:group.missing};
    var added = false, sequence = state.deepSeekSeen || 0;
    for (var i = 0; i < data.items.length; i++) {
        var item = data.items[i];
        if (item.id <= sequence) continue;
        sequence = item.id; added = true;
        group.tasks++;
        if (item.category === 'build') group.builds++;
        else if (item.category === 'voice' || item.category === 'voice-asr') {
            group.voice++;
            if (item.category === 'voice-asr') group.speech++;
        }
        else if (item.category === 'incoming') group.incoming++;
        else if (item.category === 'outgoing') group.outgoing++;
        group.missing += item.missingUsage || 0;
        if (item.cost) { group.priced++; group.minimum += item.cost.minimum; group.maximum += item.cost.maximum; }
    }
    if (!added) return;
    function amount(value) {
        if (!value) return '0.00';
        return value < 0.000001 ? '<0.000001' : value.toFixed(6).replace(/0+$/, '').replace(/\.$/, '');
    }
    var cost = group.priced ? '约 ¥' + amount(group.minimum) +
        (group.maximum !== group.minimum ? '–' + amount(group.maximum) : '') : '暂不可估算';
    var balance = (data.balance || []).map(function (value) {
        var symbol = value.currency === 'CNY' ? '¥' : value.currency === 'USD' ? '$' : value.currency + ' ';
        var number = Number(value.total);
        return symbol + (number > 0 && number < 0.01 ? amount(number) : number.toFixed(2));
    }).join(' / ');
    var seen = balance && data.checkedAt ? new Date(data.checkedAt) : null;
    var time = seen && !isNaN(seen.getTime()) ? ('0' + seen.getHours()).slice(-2) + ':' + ('0' + seen.getMinutes()).slice(-2) : '';
    var heading = group.builds === group.tasks ? group.tasks === 1 ? '出装翻译完成' : '已翻译 ' + group.tasks + ' 套出装' :
        group.voice === group.tasks ? (group.speech ? '队友语音已处理' : '语音翻译共 ' + group.voice + ' 次') :
        group.voice ? '已完成 ' + group.tasks + ' 个翻译' :
        group.builds ? '已完成 ' + group.tasks + ' 个翻译' :
        group.incoming && group.outgoing ? '发送 ' + group.outgoing + ' · 接收 ' + group.incoming :
        group.outgoing ? '发送翻译 ' + group.outgoing + ' 条' : '接收翻译 ' + group.incoming + ' 条';
    if (!showLocalToast(heading, {
        subtitle: 'DeepSeek' + (group.voice && group.voice !== group.tasks ? (group.speech ? ' · 含队友语音' : ' · 语音 ' + group.voice + ' 次')
            : !group.voice && time ? ' · 余额 ' + time : ''),
        costCaption: (group.voice ? '累计花费' : '本次花费') + (group.missing && group.priced ? '（部分）' : ''),
        cost: cost, balance: group.voice ? '' : balance ? '余额 ' + balance : '余额待查询',
        balancePending: !balance, hideBalance: group.voice > 0
    })) return;
    state.deepSeekSeen = sequence;
    group.until = now + 4000; state.expenseToast = group;
    audit('toast-shown', null, null, null, group.tasks);
}
