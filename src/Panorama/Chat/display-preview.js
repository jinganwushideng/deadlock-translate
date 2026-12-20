function closeDisplayPreview() {
    if (valid(state.previewRoot) && state.previewRoot.__dltOwnedPreview && inside(state.previewRoot, ROOT)) { try { state.previewRoot.DeleteAsync(0); } catch (_) {} }
    state.previewRoot = null;
    if (state.preview) state.preview.active = false;
}
function acceptDisplayPreview(command) {
    if (!command || typeof command.epoch !== 'string' || command.epoch.length > 40 || typeof command.revision !== 'number') return;
    if (state.preview && state.preview.epoch === command.epoch && command.revision <= state.preview.revision) return;
    if (!command.active || !command.options) { closeDisplayPreview(); state.preview = { epoch: command.epoch, revision: command.revision, active: false }; return; }
    state.preview = { epoch: command.epoch, revision: command.revision, active: true,
        until: Date.now() + Math.max(0, Math.min(12000, Number(command.remainingMs) || 0)), options: appearance(command.options) };
    drawDisplayPreview();
}
function drawDisplayPreview() {
    var preview = state.preview; if (!preview || !preview.active) return;
    var root = state.previewRoot;
    if (!valid(root) || !inside(root, ROOT)) {
        root = state.previewRoot = $.CreatePanel('Panel', ROOT, 'DltDisplayPreview'); root.__dltOwnedPreview = true;
        root.hittest = false; root.hittestchildren = false; feedStyle(root, { width: '100%', height: '100%', zIndex: '300' });
        root.nativePanel = $.CreatePanel('Panel', root, 'DltPreviewNative'); root.nativePanel.hittest = false; root.nativePanel.hittestchildren = false;
        feedStyle(root.nativePanel, { flowChildren: 'down', horizontalAlign: 'center', verticalAlign: 'top', marginTop: '28px', width: 'fit-children' });
        root.nativeTitle = $.CreatePanel('Label', root.nativePanel, 'DltPreviewNativeTitle'); root.nativeTitle.html = false; root.nativeTitle.hittest = false;
        root.nativeTitle.text = 'wait for my ult';
        feedStyle(root.nativeTitle, { color: '#1c211d', fontSize: '15px', fontWeight: 'bold', padding: '5px 9px', backgroundColor: '#d9ffee', border: '1px solid #242722', borderRadius: '3px' });
        root.nativeText = $.CreatePanel('Label', root.nativePanel, 'DltPreviewNativeText'); root.nativeText.html = false; root.nativeText.hittest = false;
        root.nativeText.AddClass('DltNativeBubblePreview');
        root.feedPanel = $.CreatePanel('Panel', root, 'DltPreviewFeed'); root.feedPanel.hittest = false; root.feedPanel.hittestchildren = false;
        feedStyle(root.feedPanel, { flowChildren: 'down', height: 'fit-children', maxHeight: '600px' }); root.samples = [];
        for (var i = 0; i < 10; i++) {
            var card = $.CreatePanel('Panel', root.feedPanel, 'DltPreviewCard' + i); card.hittest = false; card.hittestchildren = false;
            feedStyle(card, { flowChildren: 'down', width: '100%', backgroundColor: '#191d1dec', borderLeft: '3px solid #b99860', padding: '7px 10px', marginBottom: '6px' });
            var title = $.CreatePanel('Label', card, 'DltPreviewTitle' + i), label = $.CreatePanel('Label', card, 'DltPreviewText' + i);
            title.html = label.html = false; title.hittest = label.hittest = false;
            feedStyle(title, { color: '#c7ae80', fontSize: '13px', width: '100%', textOverflow: 'ellipsis' });
            feedStyle(label, { color: '#f0e5d0', width: '100%', maxHeight: '70px', whiteSpace: 'normal', textOverflow: 'shrink' });
            root.samples.push({ panel: card, title: title, text: label });
        }
    }
    var options = preview.options;
    var sample = { hero: '劳什', legacyHero: '神鞭', sender: '测试玩家', displaySender: '测试玩家', channel: 'team', stage: 'quality' };
    root.nativePanel.visible = options.mode !== 'independent'; root.feedPanel.visible = options.mode !== 'native';
    root.nativeText.style.opacity = String(options.opacity / 100); root.nativeText.style.fontSize = options.fontSize + 'px';
    root.nativeText.text = '等我大招好了再一起推进。'; layoutFeed(root.feedPanel, options); layoutFeedDensity(root.samples, options);
    for (var i = 0; i < root.samples.length; i++) {
        var slot = root.samples[i]; slot.panel.visible = i < options.lines;
        slot.title.text = '显示测试 · ' + feedCaption(sample, options); slot.text.style.fontSize = options.fontSize + 'px';
        slot.text.text = i % 2 ? '先守住基地，等队友集合。' : '等我大招好了再一起推进，先别分散。';
    }
}
function maintainDisplayPreview() {
    if (!state.preview || !state.preview.active) return;
    if (Date.now() >= state.preview.until) { closeDisplayPreview(); return; }
    if (!valid(state.previewRoot)) drawDisplayPreview();
}
