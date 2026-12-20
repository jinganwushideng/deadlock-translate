// Deterministic virtual time. Count bridge exchanges and control reads, not FPS.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const world = require('./helpers/chat-world.cjs');
const script = fs.readFileSync(process.env.DLT_CHAT_TEST_SOURCE ||
    path.join(__dirname, '../mod/panorama/scripts/dlt_chat.js'), 'utf8');
const measureOnly = process.argv.includes('--measure-only');
function fixture(options = {}) {
    return world(script, w => {
        w.extraCapabilities = ['live-term-hints'];
        Object.assign(w.config, {outgoingEnabled:true, outgoingTermHints:true, hintRevision:'1'}, options);
        w.replies = [];
        w.reply = (reply, packet) => {
            if (packet.draftText && !w.reject) reply.draftHints = {seq:packet.draftSeq, items:[]};
            w.replies.push(w.now);
            return reply;
        };
        let value = '';
        w.reads = 0;
        Object.defineProperty(w.input, 'text', {
            get() { w.reads++; return value; },
            set(s) { value = s; }
        });
    });
}
const samples = {};
for (const mode of ['closed','empty','unchanged','blurred']) {
    const w = fixture(), step = mode === 'closed' ? 200 : 50;
    if (mode !== 'closed') w.open();
    if (mode === 'unchanged' || mode === 'blurred') w.changeInput('法反');
    w.step(3000 / step, step);
    if (mode === 'blurred') w.input.focused = false;
    w.step(12000 / step, step);
    const reads = w.reads, count = w.packets.length;
    w.step(30000 / step, step);
    const packets = w.packets.slice(count);
    samples[mode] = {exchanges:packets.length, reads:w.reads-reads, drafts:packets.filter(p=>p.draftSeq).length};
    if (!measureOnly) {
        assert(packets.length > 0 && packets.length <= {closed:13, empty:45, unchanged:155, blurred:33}[mode], mode);
        assert(samples[mode].reads <= {closed:0, empty:125, unchanged:125, blurred:55}[mode], mode);
        assert.equal(samples[mode].drafts,0);
    }
    if (mode === 'blurred') {
        const first = w.packets.length;
        w.changeInput('微妲出法反和驱散');
        w.step(20,50);
        if (!measureOnly) assert(!w.packets.slice(first).some(p=>p.draftSeq));
        w.input.focused = true;
        w.step(4,50);
        if (!measureOnly) assert(w.packets.slice(first).some(p=>p.draftText==='微妲出法反和驱散'));
    }
    if (mode === 'closed') {
        w.row('new message'); w.step(1,200);
        if (!measureOnly) assert.equal(w.requests.length,1,'receive bypasses heartbeat');
        w.open(); w.step(1,50);
        if (!measureOnly) assert(w.packets.at(-1).chatOpen);
    }
    const start = w.now;
    w.changeInput('出跳刀');
    w.step(6,50);
    const index = w.packets.findIndex(p=>p.draftText === '出跳刀');
    assert(index >= 0);
    samples[mode].editToRequestMs = w.replies[index] - start;
    if (!measureOnly) assert(samples[mode].editToRequestMs <= 150);
}
console.log(JSON.stringify(samples));
if (!measureOnly) {
    const w = fixture();
    w.open(); w.step(90,50);
    w.input.text = '漏掉事件的输入';
    w.step(7,50);
    assert(w.packets.some(p => p.draftText === w.input.text));
    w.reject = true;
    w.changeInput('无有效回包');
    w.step(200,50);
    const attempts = w.packets.filter(p => p.draftText === w.input.text).length;
    assert(attempts >= 3 && attempts <= 10, 'bounded retries, got '+attempts);
    w.reject = false;
    w.changeInput('换了内容');
    w.step(3,50);
    assert(w.packets.some(p => p.draftText === w.input.text));
    w.ctx.RemoveClass('ChatExpanded'); w.input.focused = false;
    w.step(1,50);
    assert.equal(w.packets.at(-1).chatOpen,false);
    // A send hotkey must still be serviced quickly after a long pause.
    const active = fixture();
    active.open(); active.changeInput('等我复活');
    active.step(300,50);
    assert.ok(active.replies.slice(-30).every((t,i,a)=>!i || t-a[i-1] <= 200));
    // On a system without a registered hotkey the same idle draft can back off.
    const passive = fixture();
    const reply = passive.reply;
    passive.reply = (r,p) => reply({...r,hotkeyAvailable:false},p);
    passive.open(); passive.changeInput('等我复活');
    passive.step(300,50);
    const initial = passive.packets.length;
    passive.step(600,50);
    const count = passive.packets.length-initial;
    assert.ok(count>0 && count<=45);
    const at = passive.now;
    passive.changeInput('出驱散'); passive.step(3,50);
    const changed = passive.packets.findIndex(p=>p.draftText==='出驱散');
    assert.ok(changed>=0 && passive.replies[changed]-at<=150);
    console.log('PASS idle shortcut deadlines, no-hotkey exchanges in 30s', count);
    const quick = fixture({quickMessagesEnabled:true});
    quick.step(240,100);
    assert(quick.replies.slice(-20).every((t,i,a)=>!i || t-a[i-1] <= 500));
    console.log('PASS idle polling, edit latency, focus, incoming, heartbeat, retries and silent edits');
}
