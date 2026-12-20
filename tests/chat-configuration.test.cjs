// Synthetic Panorama clock. Every "missing" config below still carries a real
// reply sequence and the dynamic fields used by the chat adapter.
const assert = require('node:assert/strict');
const world = require('./helpers/chat-world.cjs');

const w = world(undefined, w => {
    Object.assign(w.config, { outgoingEnabled:true, outgoingTermHints:true, hintRevision:'1' });
    w.extraCapabilities = ['live-term-hints'];
    w.stamp = 1;
    w.compact = 0;
    w.reply = (reply, request) => {
        if (w.legacy) return reply;
        reply.configStamp = w.stamp;
        reply.hotkeyAvailable = true;
        const current = request.serverId === w.server && request.configStamp === w.stamp;
        if (current) {
            reply.config = null;
            w.compact++;
        }
        if (request.draftSeq) reply.draftHints = {seq:request.draftSeq,items:[]};
        if (w.invalid && current) {
            reply.configStamp++;
            w.invalid = false;
            w.invalidAt = w.packets.length;
        }
        return reply;
    };
});

w.open();
w.step(90,50);
assert.equal(w.packets[0].configStamp,undefined);
assert.ok(w.compact>4);
assert.ok(w.packets.every(p=>!p.configStamp || !p.metrics));
w.changeInput('出天谴');
w.step(5,50);
assert.ok(w.packets.some(p=>p.draftText==='出天谴' && !p.configStamp));
w.row('ordinary fixture');
w.step(12,50);
assert.equal(w.requests.length,1);
assert.ok(w.packets.every(p=>!p.messages.length || !p.configStamp));

w.stamp++;
w.config.outgoingTermHints = false;
w.step(24,50);
assert.equal(w.packets.at(-1).configStamp,2);
let n=w.packets.length;
w.changeInput('出跳刀');
w.step(12,50);
assert.ok(w.packets.slice(n).every(p=>!p.draftSeq));
w.invalid=true;
w.step(26,50);
assert.ok(w.invalidAt && w.packets.length>w.invalidAt);
assert.equal(w.packets[w.invalidAt].configStamp,undefined);
assert.equal(w.packets.at(-1).configStamp,2);

w.server='second-process';
w.stamp=1;
w.config.outgoingTermHints=true;
w.step(35,50);
assert.equal(w.packets.at(-1).configStamp,1);
assert.ok(w.packets.some(p=>p.serverId===w.server && p.draftText==='出跳刀'));
const oldSession=w.packets.at(-1).session;
w.match=2;
w.step(30,50);
const first=w.packets.find(p=>p.session!==oldSession);
assert.ok(first && !first.configStamp);
w.legacy=true;
w.step(15,50);
assert.ok(!w.packets.at(-1).configStamp);
console.log('PASS acknowledged settings, drafts, incoming chat, invalid stamp recovery, process and match changes, legacy fallback');
