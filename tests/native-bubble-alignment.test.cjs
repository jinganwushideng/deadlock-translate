const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');
const createWorld = require('./helpers/chat-world.cjs');

const controller = fs.readFileSync(process.env.DLT_LOCAL_CONTROLLER_SOURCE ||
    path.join(__dirname, '../mod/panorama/scripts/dlt_native_bubble.js'), 'utf8');

function start() {
    const world = createWorld();
    const scheduled = [];
    const translations = new Map();
    world.rewriteResults = results => results.map(result => {
        const translated = translations.get(world.jobs.get(result.id).text);
        return result.done && translated ? { ...result, text: translated } : result;
    });
    const advance = world.step;
    world.step = (count = 1) => {
        for (let i = 0; i < count; i++) {
            advance();
            for (const job of scheduled.splice(0)) {
                if (job.at > world.now) scheduled.push(job);
                else job.run();
            }
        }
    };
    function boot(root) {
        vm.runInNewContext(controller, {
            Date: { now: () => world.now },
            $: {
                GetContextPanel: () => root,
                Schedule: (seconds, run) => scheduled.push({ at: world.now + seconds * 1000, run }),
                RegisterEventHandler() {}
            }
        });
    }
    boot(world.hud);
    const team2 = new world.Panel('Team2Chat', world.chatContainer);
    const team2Messages = new world.Panel('Messages', team2);
    boot(team2);
    return { world, translations, team2Messages };
}

function fixture(scene, options) {
    const { world, translations } = scene;
    const row = world.bubble(options.original, options.parent);
    if (options.own) row.AddClass('IsSelf');
    if (options.id) row.SetAttributeInt('chat_message_id', options.id);
    translations.set(options.original.replace(/\s+/g, ' '), options.translated);

    const host = row.FindChildTraverse('MessageContents');
    const source = row.FindChildTraverse('MessageText');
    const paper = source.parent.parent;
    const portrait = new world.Panel('HeroImage', paper.parent);
    const label = row.FindChildTraverse('DltBubbleTranslation');
    const originalChildren = [...host.children];
    const positions = { paper: options.paperX, portrait: options.portraitX, label: options.labelX };
    const transform = () => Number(/translateX\((-?[\d.]+)px\)/.exec(label.style.transform)?.[1] || 0);
    const labelOrigin = () => label.style.horizontalAlign === 'left' && label.style.marginLeft === '0px' ? 0 : positions.label;
    let scale = options.scale ?? 1;
    let layoutAvailable = true;
    let labelPositionReads = 0;
    function observedPosition(name) {
        if (name !== 'label') return positions[name] * scale;
        labelPositionReads++;
        if (options.labelReport === 'previous-frame') return positions.label * scale;
        return (labelOrigin() + (options.labelReport === 'transformed' ? transform() : 0)) * scale;
    }
    function positionAPI(panel, name) {
        panel.GetPositionWithinAncestor = ancestor => {
            assert.equal(ancestor, host);
            return !options.windowFallback && layoutAvailable ? [observedPosition(name), 0] : undefined;
        };
        panel.GetPositionWithinWindow = () => {
            if (!options.windowFallback || !layoutAvailable) throw new Error('Coordinates are unavailable');
            return { x: options.windowX + observedPosition(name), y: 0 };
        };
    }
    host.GetPositionWithinWindow = () => ({ x: options.windowX, y: 0 });
    positionAPI(paper, 'paper');
    positionAPI(portrait, 'portrait');
    positionAPI(label, 'label');
    function measure() {
        paper.actuallayoutwidth = options.paperWidth * scale;
        paper.actuallayoutheight = options.paperHeight * scale;
        portrait.actuallayoutwidth = 28 * scale;
        label.actualuiscale_x = scale;
        label.actuallayoutwidth = label.text ? options.labelWidth * scale : 0;
        label.actuallayoutheight = label.text ? options.labelHeight * scale : 0;
        label.actualyoffset = paper.actuallayoutheight;
    }
    label.onNativeTextWrite = measure;
    measure();
    return {
        row, host, source, label, positions,
        setScale(value) { scale = value; measure(); },
        setLayoutAvailable(value) { layoutAvailable = value; },
        checkAligned(edge) {
            const target = positions.paper + (edge === 'right' ? options.paperWidth - options.labelWidth : 0);
            assert(Math.abs((labelOrigin() + transform() - target) * scale) < 0.5);
            assert.equal(labelPositionReads, 0, 'The renderer must not depend on how Panorama reports the translated position');
            assert.equal(label.style.marginRight, '0px');
            assert.equal(label.parent, host);
            assert.deepEqual(host.children, originalChildren);
            assert.equal(label.actualyoffset, paper.actuallayoutheight);
            assert.equal(label.actuallayoutheight, options.labelHeight * scale);
            assert.equal(source.parent.parent, paper);
        }
    };
}

function short(overrides = {}) {
    return { original: 'hello', translated: '你好', paperX: 96, paperWidth: 72, paperHeight: 30, portraitX: 175,
        labelX: 11, labelWidth: 68, labelHeight: 24, ...overrides };
}

for (const [scale, windowFallback, labelReport] of [
    [0.75, false, 'transformed'], [1, false, 'layout'], [1.5, false, 'previous-frame'], [2, true, 'transformed']
]) {
    test(`short friendly bubble follows the right-hand portrait at ${scale}× HUD scale with ${labelReport} position reads`, () => {
        const scene = start();
        const item = fixture(scene, short({ scale, windowFallback, labelReport, windowX: 349 }));
        scene.world.step(12);
        assert.equal(item.label.text, '你好');
        assert.equal(item.source.text, 'hello');
        item.checkAligned('right');
        const originalTransform = item.label.style.transform;
        scene.world.step(20);
        assert.equal(item.label.style.transform, originalTransform, 'Repeated measurements must not accumulate a shift');
    });
}

test('mixed local echo and incoming messages keep separate multiline stacks on both HUD sides', () => {
    const scene = start();
    const cases = [
        [short({ id: 1, original: 'short peer', translated: '收到', scale: 0.85 }), 'right'],
        [short({ id: 2, own: true, original: 'long local line with wrapped words', translated: '我先过去。\n请在入口等我。',
            paperX: 33, paperWidth: 160, paperHeight: 65, portraitX: 0, labelWidth: 174, labelHeight: 48, scale: 1.25 }), 'left'],
        [short({ id: 3, original: 'hold this side\nbefore that corner', translated: '先守住这一侧。\n到拐角再集合。\n注意左边。',
            paperX: 75, paperWidth: 140, paperHeight: 70, portraitX: 220, labelWidth: 170, labelHeight: 72,
            scale: 1.5, parent: scene.team2Messages }), 'right'],
        [short({ id: 4, own: true, original: 'second local echo', translated: '我到了', paperX: 43, portraitX: 0,
            scale: 1.5, parent: scene.team2Messages }), 'left']
    ];
    const rows = cases.map(([options]) => fixture(scene, options));
    scene.world.step(20);
    assert.equal(scene.world.requests.length, rows.length);
    for (const [index, [options, edge]] of cases.entries()) {
        const row = rows[index];
        assert.equal(row.label.text, options.translated);
        assert.equal(row.source.text, options.original);
        row.checkAligned(edge);
    }
    assert.equal(new Set(rows.map(row => row.host)).size, rows.length);
});

test('an active row realigns after a native resize and a recycled row never keeps old text', () => {
    const scene = start();
    const item = fixture(scene, short({ id: 8 }));
    scene.world.step(12);
    item.checkAligned('right');

    item.positions.paper = 47;
    item.positions.portrait = 0;
    item.setScale(1.6);
    scene.world.step(3);
    item.checkAligned('left');

    item.setLayoutAvailable(false);
    item.row.SetAttributeInt('chat_message_id', 9);
    item.source.text = 'take over after reset';
    scene.translations.set(item.source.text, '重新出发');
    scene.world.step(10);
    assert.equal(item.label.text, '重新出发');
    item.setLayoutAvailable(true);
    item.positions.paper = 125;
    item.positions.portrait = 204;
    scene.world.step(3);
    item.checkAligned('right');

    item.row.AddClass('Expired');
    const lastTransform = item.label.style.transform;
    item.positions.paper = 15;
    const writes = item.label.nativeTextWrites;
    scene.world.step(10);
    assert.equal(item.label.style.transform, lastTransform);
    assert.equal(item.label.nativeTextWrites, writes);
    assert(item.row.BHasClass('Expired'));
});

test('wrapped DltBubbleTranslationBox aligns the outer frame while keeping the inner label padding-free', () => {
    const scene = start();
    const { world, translations } = scene;
    const row = world.bubble('vindicta swap an item,');
    translations.set('vindicta swap an item,', '薇妲（Vindicta）换件装备，');
    const host = row.FindChildTraverse('MessageContents');
    const source = row.FindChildTraverse('MessageText');
    const paper = source.parent.parent;
    const portrait = new world.Panel('HeroImage', paper.parent);
    const oldLabel = row.FindChildTraverse('DltBubbleTranslation');
    host.children = host.children.filter(c => c !== oldLabel);
    const frame = new world.Panel('DltBubbleTranslationBox', host, 'DltBubbleTranslationBox DltNativeBubbleBox');
    frame.visible = true; frame.style.opacity = '0'; frame.style.visibility = 'visible';
    frame.actuallayoutwidth = 0; frame.actuallayoutheight = 0;
    const label = new world.Panel('DltBubbleTranslation', frame, 'DltBubbleTranslation DltNativeBubbleTemplate');
    require('./helpers/native-bubble.cjs').prepare(label);
    label.actualxoffset = 0; label.actualyoffset = 0; label.nativePrelaidOut = true;
    paper.GetPositionWithinAncestor = () => [20, 0];
    portrait.GetPositionWithinAncestor = () => [210, 0];
    paper.actuallayoutwidth = 180;
    portrait.actuallayoutwidth = 28;
    frame.actualuiscale_x = 1;
    label.onNativeTextWrite = value => {
        frame.actuallayoutwidth = value ? 224 : 0;
        frame.actuallayoutheight = value ? 54 : 0;
        label.actuallayoutwidth = value ? 205 : 0;
        label.actuallayoutheight = value ? 46 : 0;
    };
    world.step(12);
    assert.equal(label.text, '薇妲（Vindicta）换件装备，');
    assert.equal(label.style.opacity, '1');
    assert.equal(frame.style.opacity, '0.9');
    assert(frame.BHasClass('DltNativeReady'));
    assert.equal(frame.style.marginRight, '0px');
    assert.equal(frame.style.transform, 'translateX(-24px)');
    const stable = frame.style.transform;
    world.step(10);
    assert.equal(frame.style.transform, stable);
    assert.equal(label.style.transform, undefined);
});
