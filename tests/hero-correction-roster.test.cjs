const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const world = require('./helpers/chat-world.cjs');
const canonical = require('../src/Bridge/data/hero-correction.json').heroes.map(hero => hero.english);
const heroes = canonical.slice(0, 12);
const otherHeroes = canonical.slice(12, 24);
const labels = Object.fromEntries(canonical.map((english, i) => ['fixture' + i, { name: '角色' + i, english }]));
labels.unavailable = { name: '仅供显示' };
const raw = fs.readFileSync(path.join(__dirname, '../mod/panorama/scripts/dlt_chat.js'), 'utf8')
    .replace('var heroLabels = {}; // __DLT_HERO_LABELS__', 'var heroLabels = ' + JSON.stringify(labels) + ';')
    .replace('    function audit(', `    globalThis.fixtureQueueOutgoing = function (id, text) {
        state.outgoingKnown[id] = {id, channel:'team', created: Date.now(), heroCorrectionToken:captureCorrectionToken()};
        state.outgoingQueue.push({ id: id, text: text, channel: 'team' }); state.forcePoll = true;
    };
    function audit(`).replace('globalThis.fixtureQueueOutgoing', 'globalThis.__fixtureQueueOutgoing');

let seq = 0;
function typed(w, id, parent, paneltype) {
    const panel = new w.Panel(id, parent);
    panel.paneltype = paneltype;
    return panel;
}
function addTopBar(w, names = heroes) {
    const bar = typed(w, '', w.root, 'CitadelHudTopBar');
    const chats = new w.Panel('ChatContainer', bar);
    for (const id of ['Team1Chat', 'Team2Chat']) new w.Panel('Messages', typed(w, id, chats, 'CitadelHudTopBarChat'));
    const teams = new w.Panel('TeamsContainer', bar);
    for (let side = 0; side < 2; side++) {
        const team = typed(w, side === 0 ? 'TeamFriendly' : 'TeamEnemy', teams, 'CitadelHudTopBarTeam');
        team.AddClass('team' + (side + 1));
        const players = typed(w, 'PlayersContainer', typed(w, 'PlayerContents', team, 'Panel'), 'Panel');
        for (const name of names.slice(side * 6, side * 6 + 6)) {
            const player = typed(w, '', players, 'CitadelHudTopBarPlayer');
            const label = typed(w, '', player, 'Label');
            label.AddClass('HeroName');
            label.text = name ? 'fixture' + canonical.indexOf(name) : 'unavailable';
            new w.Panel('', player, 'PlayerName').text = 'SYNTHETIC_ACCOUNT_' + canonical.indexOf(name);
        }
    }
    return bar;
}
function reparent(panel, parent) {
    if (panel.parent) panel.parent.children = panel.parent.children.filter(child => child !== panel);
    panel.parent = parent;
    if (parent) parent.children.push(panel);
}
function setup({ lite = false, cap = true, enabled = true, match = 0, lobbyBar = false } = {}) {
    return world(lite ? raw.replace('var LITE = false', 'var LITE = true') : raw, w => {
        // Replace the lightweight chat fixture with the installed game's top-bar hierarchy.
        w.destroy(w.chatContainer);
        w.match = match;
        w.extraCapabilities = cap ? ['hero-correction-roster-v1'] : [];
        w.config.heroNameCorrectionEnabled = enabled;
        if (lobbyBar) w.lobbyBar = addTopBar(w);
    });
}
function enter(w, match = 1, names = heroes) {
    w.match = match;
    const bar = addTopBar(w, names);
    w.step(12);
    return bar;
}
function incoming(w) {
    const begin = w.packets.length;
    const original = 'synthetic line ' + (++seq);
    w.row(original);
    w.step(14);
    const packets = w.packets.slice(begin).filter(packet => packet.messages.some(message => message.text === original));
    assert(packets.length > 0, 'ordinary incoming text reaches bridge');
    return packets;
}
function outgoing(w, text = 'synthetic outgoing ' + (++seq), steps = 7) {
    const begin = w.packets.length;
    w.queueSyntheticOutgoing('fixture-outgoing-' + (++seq), text);
    w.step(steps);
    const packets = w.packets.slice(begin).filter(packet => packet.outgoing.some(message => message.text === text));
    assert(packets.length > 0, 'ordinary outgoing text reaches bridge');
    return packets;
}
function omitted(packets) {
    assert(packets.every(packet => !Object.hasOwn(packet, 'heroCorrectionRoster')));
}
function present(packets, names = heroes) {
    assert(packets.length > 0);
    for (const packet of packets) {
        assert.deepEqual(packet.heroCorrectionRoster, [...names].sort());
        assert(!JSON.stringify(packet.heroCorrectionRoster).includes('SYNTHETIC_ACCOUNT'));
        assert(encodeURIComponent(JSON.stringify(packet)).length <= 6000);
    }
}
function playerOn(bar, side, index) {
    return bar.FindChildTraverse(side).FindChildTraverse('PlayersContainer').children[index];
}

for (const lite of [false, true]) {
    const w = setup({ lite });
    omitted(incoming(w));
    const first = enter(w, '18446744073709551615');
    omitted(w.packets.filter(packet => !packet.messages.length && !packet.outgoing.length));
    // The existing history row may be reprocessed by regular chat after transition.
    // Fresh rows and outgoing jobs use the new proved lineup.
    present(incoming(w));
    present(outgoing(w));

    const label = playerOn(first, 'TeamEnemy', 5).FindChildrenWithClassTraverse('HeroName')[0];
    label.text = 'fixture0';
    omitted(outgoing(w, undefined, 1)); // duplicate inside the display cache's one-second TTL
    label.text = 'unavailable';
    omitted(outgoing(w, undefined, 1)); // a real display label can still lack a canonical English entry
    label.text = 'fixture11';
    w.destroy(playerOn(first, 'TeamEnemy', 5));
    omitted(outgoing(w, undefined, 1)); // the old complete display cache cannot fill an empty slot

    const old = first;
    w.match = 2;
    w.step(10);
    omitted(incoming(w)); // still mounted between matches
    reparent(old, null);
    const next = enter(w, 2, otherHeroes);
    present(incoming(w), otherHeroes);
    reparent(next, null);
    reparent(old, w.root);
    w.match = '18446744073709551615';
    w.step(10);
    omitted(incoming(w)); // an A -> B -> A route cannot make A again this scene

    reparent(old, null);
    const clean = enter(w, 3);
    const nativePlayer = playerOn(clean, 'TeamFriendly', 0);
    reparent(nativePlayer, null);
    const retiredPlayer = playerOn(next, 'TeamFriendly', 0);
    reparent(retiredPlayer, clean.FindChildTraverse('TeamFriendly').FindChildTraverse('PlayersContainer'));
    omitted(incoming(w)); // old native player restored in an otherwise current top bar
    reparent(retiredPlayer, null);
    reparent(nativePlayer, clean.FindChildTraverse('TeamFriendly').FindChildTraverse('PlayersContainer'));
    omitted(incoming(w)); // no proof at capture time during the initial replacement scan
    present(incoming(w));
    clean.visible = false;
    omitted(outgoing(w));
    clean.visible = true;
    w.match = undefined;
    w.step(2);
    omitted(incoming(w));
    w.match = 3;
    w.step(2);
    omitted(incoming(w)); // invalid ID broke the old scene's proof
    w.match = 0;
    w.step(10);
    omitted(incoming(w));
    console.log(`PASS ${lite ? 'Lite' : 'Full'} lobby, send/receive, display cache, A→B→A, hidden HUD, recycled player and lost identity`);
}

for (const field of ['buildId', 'version']) {
    const w = setup();
    enter(w);
    present(outgoing(w));
    w.reply = reply => ({ ...reply, [field]: 'mismatch' });
    w.refresh();
    omitted(outgoing(w));
}
{
    const w = setup();
    const bar = enter(w);
    present(incoming(w));
    const duplicate = addTopBar(w, otherHeroes);
    omitted(incoming(w)); // no selection between two mounted roots
    w.destroy(duplicate);
    w.step(4);
    present(incoming(w));
    const label = playerOn(bar, 'TeamFriendly', 0);
    const hidden = typed(w, '', label, 'Label');
    hidden.AddClass('HeroNameHidden');
    hidden.text = 'fixture12';
    omitted(incoming(w)); // native and alternative HUD labels disagree
}
for (const options of [{ cap: false }, { enabled: false }, { enabled: undefined }]) {
    const w = setup(options);
    if ('enabled' in options && options.enabled === undefined) delete w.config.heroNameCorrectionEnabled;
    enter(w);
    omitted(incoming(w));
}
{
    const w = setup({ lobbyBar: true });
    w.match = 1;
    w.step(12);
    omitted(incoming(w)); // the first match can inherit a valid native-looking lobby top bar
    w.destroy(w.lobbyBar);
    const bar = enter(w);
    present(incoming(w));
    reparent(bar, null);
    const partial = enter(w, 1, heroes.slice(0, 11));
    omitted(incoming(w));
    w.destroy(partial);
}
{
    const w = setup({ match: 1 });
    enter(w);
    omitted(incoming(w)); // starting the adapter mid-match cannot establish provenance
}
{
    const w = setup();
    enter(w);
    for (const invalid of [9007199254740992, '18446744073709551616', true, null, {}, '01', '1e5']) {
        w.match = invalid;
        w.step(2);
        omitted(incoming(w));
    }
    w.getMatch = () => { throw new Error('synthetic unavailable binding'); };
    w.step(2);
    omitted(incoming(w));
}
{
    const w = setup();
    enter(w);
    present(outgoing(w));
    w.server = 'replacement';
    w.refresh(); // currently paired run id differs from new response
    const toNew = w.packets.find(packet => packet.serverId === 'replacement');
    assert(toNew, 'new server was probed');
    omitted([toNew]);
    w.step(6); // require two stable samples after the new server handshake
    present(outgoing(w));
    w.extraCapabilities = [];
    w.refresh();
    omitted(outgoing(w));
    w.extraCapabilities = ['hero-correction-roster-v1'];
    w.config.heroNameCorrectionEnabled = false;
    w.refresh();
    omitted(outgoing(w));
}
{
    const w = setup({ cap: false });
    enter(w);
    w.extraCapabilities = ['hero-correction-roster-v1'];
    w.reply = reply => ({ ...reply, session: 'previous-match-session' });
    w.refresh();
    w.step(1, 4800);
    w.reply = undefined;
    w.extraCapabilities = [];
    w.step(60);
    omitted(outgoing(w));
}
{
    const w = setup({ cap: false });
    enter(w);
    w.extraCapabilities = ['hero-correction-roster-v1'];
    w.refresh();
    w.holdBridge = true;
    w.step(1, 4600);
    w.extraCapabilities = [];
    w.holdBridge = false;
    w.step(60);
    omitted(outgoing(w));
}
{
    const w = setup();
    enter(w);
    present(outgoing(w));
    omitted(outgoing(w, 'x'.repeat(5600)));
}
console.log('PASS capability, stale responses, invalid native IDs, official names, restart and encoded 6000 budget');
