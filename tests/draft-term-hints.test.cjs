const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const world = require('./helpers/chat-world.cjs');
const {attach, shown} = require('./helpers/term-hints.cjs');

const urls = {
    abrams: 'file://{images}/heroes/bull_sm.psd',
    skin: 's2r://panorama/images/items/vitality/metal_skin.vtex',
    vindicta: 'file://{images}/heroes/hornet_sm.png',
    paige: 'file://{images}/heroes/bookworm_sm.psd',
};
const raw = fs.readFileSync(path.resolve(__dirname, '../mod/panorama/scripts/dlt_chat.js'), 'utf8')
    .replace('var draftIcons = {}; // __DLT_DRAFT_ICONS__', 'var draftIcons = {"vindicta":"heroes/hornet_sm.png"};');

function prepare(lite, transport = 'fragment') {
    return world(lite ? raw.replace('var LITE = false', 'var LITE = true') : raw, w => {
        attach(w);
        w.config.transport = transport;
        w.config.outgoingEnabled = true;
        w.config.outgoingTermHints = true;
        w.config.outgoingTargetLanguage = 'ja';
        w.config.hintRevision = '0:official';
        w.config.outgoingTermHintDisplay = 'bilingual';
        w.extraCapabilities = ['live-term-hints'];
        w.hints = [];
        w.reply = (reply, packet) => {
            if (!packet.draftText) return reply;
            assert.equal(packet.draftSeq, packet.seq);
            w.hints.push(packet.draftText);
            const s = packet.draftText;
            const items = [];
            const hero = s.match(/佩吉|paige|peggy/i);
            if (hero) items.push({matched:hero[0], zh:'佩吉', en:'Paige', icon:urls.paige, kind:'hero'});
            if (s.includes('盾男')) items.push({matched:'盾男', zh:'盾男', en:'Shield Guy', icon:'', kind:'term'});
            if (s.includes('蓝牛')) items.push({
                matched: '蓝牛', zh: w.config.hintRevision.endsWith(':legacy') ? '蓝牛' : '亚伯兰',
                en: 'Abrams', icon: urls.abrams, kind: 'hero',
            });
            if (s.includes('铁骨')) items.push({matched: s.includes('铜皮铁骨') ? '铜皮铁骨' : '铁骨',
                zh: '铜皮铁骨', en: 'Metal Skin', icon: urls.skin, kind: 'item'});
            if (s.includes('女巫')) items.push({matched: '女巫', zh: '薇妲', en: 'Vindicta', kind: 'hero'});
            if (s.includes('推线')) items.push({matched: '推线', zh: '推线', en: 'Push Lane', icon: '', kind: 'term'});
            if (s.includes('私人')) items.push({matched: '<私人>', zh: '私人术语', en: '__proto__',
                icon: 'https://example.test/icon.svg', kind: 'term'});
            if (s.includes('灵瓮')) items.push({matched: '灵瓮', zh: '运灵瓮', en: 'Run Urn', icon: '', kind: 'term'});
            if (s.includes('反补')) items.push({matched: '反补', zh: '反补', en: 'Deny', icon: '', kind: 'term'});
            reply.draftHints = {seq: w.wrongSeq ? packet.draftSeq - 1 : packet.draftSeq, items};
            return reply;
        };
    });
}

const abrams = [['蓝牛 → 亚伯兰', 'Abrams'], urls.abrams];
const skin = [['铜皮铁骨', 'Metal Skin'], urls.skin];
for (const lite of [false, true]) {
    const hero = prepare(lite);
    hero.open();
    for (const draft of ['佩吉', 'peggy', 'Paige', '佩吉在右边', '佩吉、盾男']) {
        hero.changeInput(draft);
        hero.step(14, 50);
        const expected = [[[draft === 'peggy' ? 'peggy → 佩吉' : '佩吉', 'Paige'], urls.paige]];
        if (draft.includes('盾男')) expected.push([['盾男', 'Shield Guy'], '词']);
        assert.deepEqual(shown(hero), expected, draft);
        assert.equal(hero.input.text, draft);
    }
    hero.changeInput('佩'); hero.step(12, 50);
    assert.deepEqual(shown(hero), []);
    assert(hero.packets.every(p=>!p.outgoing.length && !p.messages.length));
    console.log('PASS', lite ? 'Lite' : 'Full', 'Paige, alternate spelling, multiple heroes, text fallback, partial IME input');
    const keys = prepare(lite);
    keys.ctx.FindChildTraverse('ChatTargetLabel').text = '[ALLIES]';
    const orig = keys.reply;
    let seq = 0, batch = [];
    keys.reply = (reply, packet) => {
        reply.sendHotkeys = batch.splice(0);
        return orig(reply,packet);
    };
    const typeKeys = value => { keys.changeInput(value); keys.step(14,50); };
    const view = () => keys.packets.at(-1).hintTicket;
    const push = (slot,ticket=view()) => batch.push({seq:++seq,at:keys.now,hintSlot:slot,hintTicket:ticket});
    const press = slot => { push(slot); keys.step(10,50); };
    const cards = () => keys.ctx.FindChildTraverse('DltTermHints').children[0].children.filter(c=>c.visible);
    const check = expected => {
        assert.deepEqual(cards().map(c=>c.children[4].visible),expected);
        assert.deepEqual(cards().map(c=>c.children[3].text),expected.map((_,i)=>String(i+1)));
        assert.deepEqual(cards().map(c=>c.style.opacity),expected.map(off=>off?'0.54':'1'));
    };
    keys.open(); typeKeys('蓝牛和铜皮铁骨');
    assert(view()>0); check([false,false]);
    press(1); check([true,false]); press(1); check([false,false]);
    press(2); check([false,true]);
    const old = view();
    typeKeys('铜皮铁骨'); check([true]);
    push(1,old); keys.step(10,50); check([true]);
    typeKeys('蓝牛和铜皮铁骨'); check([true,true]);
    press(0); check([true,true]); press(2); check([true,false]); press(0); check([false,false]);
    press(1); typeKeys('蓝牛和铜皮铁骨继续'); check([true,false]);
    assert.equal(keys.input.text,'蓝牛和铜皮铁骨继续');
    keys.ctx.RemoveClass('ChatExpanded'); keys.input.focused=false; keys.step(8,50);
    keys.open(); typeKeys('蓝牛和铜皮铁骨'); check([false,false]);
    push(1,old); keys.step(10,50); check([false,false]);
    press(0); typeKeys('蓝牛和铜皮铁骨推线'); check([true,true,true]);
    typeKeys(''); typeKeys('蓝牛和铜皮铁骨'); check([false,false]);
    assert(keys.packets.every(p=>!p.outgoing.length));
    keys.step(125,50);
    push(1); push(null); keys.step(12,50);
    const queued = keys.packets.flatMap(p=>p.outgoing);
    assert(queued.length);
    assert.deepEqual(queued[0].termSelection,{all:false,names:['abrams']});
    assert.equal(queued[0].text,'蓝牛和铜皮铁骨');
    console.log('PASS',lite?'Lite':'Full','individual, all, restore, reorder, stale view, reset, delayed and immediate send');
    // Count actual UI writes: a hide and reshow within one tick is still a flash.
    const steady = prepare(lite);
    steady.open();
    steady.changeInput('蓝牛'); steady.step(12,50);
    const host = steady.ctx.FindChildTraverse('DltTermHints');
    const card = host.children[0].children[0];
    let moves = 0, writes = 0;
    const move = host.parent.MoveChildBefore;
    host.parent.MoveChildBefore = function(...args){ moves++; return move.apply(this,args); };
    for (const [panel,field] of [[host,'visible'],[card,'visible'],[card.children[2].children[0],'text'],[card.children[2].children[1],'text']]) {
        let v = panel[field];
        Object.defineProperty(panel,field,{get(){return v;},set(value){writes++;v=value;},configurable:true});
    }
    for (const input of ['蓝牛来','蓝牛来一','蓝牛来一个','蓝牛来一','蓝牛来个','蓝牛来个铁','蓝牛来个铁骨']) {
        steady.changeInput(input);
        for(let step=0;step<12;step++){steady.step(1,50);assert.deepEqual(shown(steady)[0],abrams);}
    }
    assert.deepEqual(shown(steady),[abrams,[['铁骨 → 铜皮铁骨','Metal Skin'],urls.skin]]);
    assert.equal(moves,0,'no remount during edits');
    assert.equal(writes,0,'no rewriting existing cards during edits');
    steady.changeInput('蓝牛来个铁');
    assert.deepEqual(shown(steady),[abrams]);
    steady.changeInput('');
    assert.deepEqual(shown(steady),[]);
    const w = prepare(lite);
    const type = value => { w.changeInput(value); w.step(10, 50); };
    assert.equal(w.ctx.FindChildTraverse('DltTermHints'), null);
    w.open();
    type('蓝牛');
    assert.deepEqual(shown(w), [abrams]);
    type('蓝牛和铜皮铁骨');
    assert.deepEqual(shown(w), [abrams, skin]);
    assert(w.ctx.BHasClass('DltHintsOne'));
    w.step(25, 50);
    assert.equal(w.hints.length, 2);
    assert.equal(w.input.text, '蓝牛和铜皮铁骨');
    assert(w.input.focused);

    type('蓝牛铁骨女巫推线<私人>灵瓮反补');
    assert.equal(shown(w).length, 6);
    assert(w.ctx.BHasClass('DltHintsTwo'));
    assert.deepEqual(shown(w)[2], [['女巫 → 薇妲', 'Vindicta'], urls.vindicta]);
    assert.deepEqual(shown(w)[3], [['推线', 'Push Lane'], '词']);
    assert.deepEqual(shown(w)[4], [['<私人> → 私人术语', '__proto__'], '词']);

    type('蓝牛');
    const beforeMode = w.hints.length;
    w.config.outgoingTermHintDisplay = 'zh'; w.step(8, 50);
    assert.deepEqual(shown(w), [[['蓝牛 → 亚伯兰'], urls.abrams]]);
    w.config.outgoingTermHintDisplay = 'en'; w.step(8, 50);
    assert.deepEqual(shown(w), [[['蓝牛 → Abrams'], urls.abrams]]);
    assert.equal(w.hints.length, beforeMode);
    w.config.outgoingTermHintDisplay = 'bilingual'; w.step(8, 50);
    assert.deepEqual(shown(w), [abrams]);

    for (const setting of ['outgoingTermHints', 'outgoingEnabled', 'enabled']) {
        w.config[setting] = false; w.step(8, 50);
        assert.deepEqual(shown(w), []);
        const count = w.hints.length;
        type('蓝牛铜皮铁骨');
        assert.equal(w.hints.length, count);
        w.config[setting] = true; w.step(12, 50);
        assert.deepEqual(shown(w), [abrams, skin]);
        type('蓝牛');
    }
    w.config.hintRevision = '0:legacy'; w.step(12, 50);
    assert.deepEqual(shown(w), [[['蓝牛', 'Abrams'], urls.abrams]]);
    w.changeInput('');
    assert.deepEqual(shown(w), []);
    type('没匹配');
    assert.deepEqual(shown(w), []);
    type('蓝牛');
    w.ctx.RemoveClass('ChatExpanded'); w.input.focused = false; w.step(1, 50);
    assert.deepEqual(shown(w), []);
    assert(!w.ctx.BHasClass('DltHintsOne'));
    assert(w.packets.every(p => !p.outgoing.length && !p.messages.length));
    assert(!w.packets.some(p => JSON.stringify(p.logs).includes('蓝牛')));
    console.log('PASS', lite ? 'Lite' : 'Full', 'dynamic mount, focus, display modes, switches, legacy name, deletion and closure');
}
{
    const w = prepare(false);
    w.open();
    w.wrongSeq = true;
    w.changeInput('蓝牛'); w.step(10, 50);
    assert(w.hints.length > 0);
    assert.deepEqual(shown(w), []);
    w.wrongSeq = false; w.step(8, 50);
    assert.deepEqual(shown(w), [abrams]);

    w.changeInput('铜皮铁骨'); w.step(2, 50);
    w.changeInput('推线'); w.step(1, 50);
    assert.deepEqual(shown(w), []);
    w.step(8, 50);
    assert.deepEqual(shown(w), [[['推线', 'Push Lane'], '词']]);

    w.holdBridge = true; w.changeInput('蓝牛'); w.step(5, 50);
    w.holdBridge = false; w.changeInput('铜皮铁骨'); w.step(1, 4800); w.step(65, 100);
    assert.deepEqual(shown(w), [skin]);
    const last = w.packets.at(-1).session;
    w.match++;
    w.step(4, 50);
    assert.deepEqual(shown(w), []);
    w.step(20, 50);
    assert.notEqual(w.packets.at(-1).session, last);
    assert.deepEqual(shown(w), [skin]);
}
{
    const w = prepare(true);
    w.open();
    for (const value of ['蓝', '蓝牛', '蓝牛铁', '蓝牛铁骨']) { w.changeInput(value); w.step(1, 50); }
    assert.deepEqual(w.hints, []);
    w.step(8, 50);
    assert.deepEqual(w.hints, ['蓝牛铁骨']);
    w.changeInput('蓝牛'.repeat(480)); w.step(10, 50);
    assert(!w.packets.some(p => p.draftText?.length > 900));
    assert(w.ctx.GetChildCount() < 12);
    w.extraCapabilities = []; w.step(8, 50);
    assert.deepEqual(shown(w), []);
    const count = w.hints.length;
    w.changeInput('蓝牛'); w.step(10, 50);
    assert.equal(w.hints.length, count);
}
{
    const w = prepare(true, 'navigation');
    w.open(); w.changeInput('蓝牛#试+草稿'); w.step(30, 100);
    assert.deepEqual(shown(w), [abrams]);
    assert(w.urls.some(s => s.includes('#dlt=') && require('./helpers/bridge-wire.cjs').read(s).draftText === '蓝牛#试+草稿'));
    assert(w.urls.every(s => !s.includes('?')));

}
console.log('PASS debounce, stale replies, transport recovery, scene change, budget, capability and navigation privacy');
