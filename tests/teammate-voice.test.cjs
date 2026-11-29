const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const world = require('./helpers/chat-world.cjs');

function voiceWorld() {
    const w = world();
    w.Panel.prototype.MoveChildBefore = function (child, sibling) {
        this.children = this.children.filter(item => item !== child);
        this.children.splice(this.children.indexOf(sibling), 0, child);
    };
    w.Panel.prototype.BLoadLayout = function (uri) {
        if (uri !== 'file://{resources}/layout/dlt_voice_captions.xml') return false;
        const layout = fs.readFileSync(path.join(__dirname, '../mod/panorama/layout/dlt_voice_captions.xml'), 'utf8');
        assert.match(layout, /dlt_chat\.vcss_c/);
        assert.match(layout, /id="DltVoiceCaptions"/);
        new w.Panel('DltVoiceCaptions', this);
        return true;
    };
    return w;
}

test('voice gate follows the local team and hides subtitles on lost connectivity', () => {
    const w = voiceWorld();
    const topBar = new w.Panel('TopBar', w.root);
    w.root.children = w.root.children.filter(panel => panel !== w.chatContainer);
    w.chatContainer.parent = topBar;
    topBar.children.push(w.chatContainer);
    const teams = new w.Panel('TeamsContainer', topBar);
    const addTeam = (id, cls) => {
        const team = new w.Panel(id, teams, cls);
        team.paneltype = 'CitadelHudTopBarTeam';
        return new w.Panel('PlayersContainer', team);
    };
    const addPlayer = (team, cls) => {
        const player = new w.Panel('', team, cls);
        player.paneltype = 'CitadelHudTopBarPlayer';
        return player;
    };
    const one = addTeam('TeamFriendly', 'team1');
    const two = addTeam('TeamEnemy', 'team2');
    const enemy = addPlayer(one, 'VoiceActive');
    const local = addPlayer(two, 'LocalPlayer VoiceActive');
    const teammate = addPlayer(two, '');
    const packet = () => {
        w.step(18);
        return w.packets.at(-1);
    };
    assert.equal('teammateSpeaking' in packet(), false);
    w.voice = { enabled: true };
    assert.equal(packet().teammateSpeaking, false, 'enemy and self voices stay excluded');
    // Start between periodic heartbeats. Both edges of the short utterance
    // must go out on their next normal tick, including a release before 220 ms.
    const beforeHeartbeat = w.packets.length;
    for (let i = 0; i < 6 && w.packets.length === beforeHeartbeat; i++) w.step(1, 100);
    assert.ok(w.packets.length > beforeHeartbeat);
    teammate.AddClass('VoiceActive');
    w.step(1, 100);
    assert.equal(w.packets.at(-1).teammateSpeaking, true);
    teammate.cls.delete('VoiceActive');
    w.step(1, 100);
    assert.equal(w.packets.at(-1).teammateSpeaking, false);
    teammate.AddClass('PartyVoiceActive');
    assert.equal(packet().teammateSpeaking, true);
    teammate.cls.delete('PartyVoiceActive');
    assert.equal(packet().teammateSpeaking, false);
    enemy.cls.delete('VoiceActive');
    w.voice.measureHud = true;
    w.voice.caption = { id: 1, utterance: 9, language: 'en', text: 'Fall back!', translation: null, revision: 0 };
    assert.deepEqual(JSON.parse(JSON.stringify(packet().voiceShown)), [{ utterance: 9, stages: 1 }]);
    const caption = w.root.FindChildTraverse('DltVoiceCaption1');
    const row = w.root.FindChildTraverse('DltVoiceCaption1Row');
    const original = w.root.FindChildTraverse('DltVoiceCaption1Original');
    assert.equal(w.root.FindChildTraverse('DltVoiceCaption1Language').text, 'EN');
    assert(row.BHasClass('DltVoiceCaption-live'));
    assert.match(caption.text, /^Fall back!.*▌/);
    assert.equal(original.visible, false);
    w.voice.caption = { ...w.voice.caption, translation: '撤', translationPhase: 'streaming', revision: 1 };
    assert.equal(packet().voiceShown[0].stages, 19);
    assert.match(caption.text, /^撤.*▌/);
    assert.equal(original.text, 'Fall back!');
    assert.equal(original.visible, true);
    w.voice.caption = { ...w.voice.caption, translation: '撤退！', translationPhase: null, revision: 2, final: true };
    assert.equal(packet().voiceShown[0].stages, 23);
    assert.equal(packet().voiceShown.length, 1, 'repeated rendering does not create extra receipts');
    assert.equal(caption.text, '撤退！');
    assert(row.BHasClass('DltVoiceCaption-done') && !row.BHasClass('DltVoiceCaption-live'));
    assert.equal(w.root.FindChildTraverse('DltVoiceCaption1'), caption, 'streaming revisions reuse the same label');
    assert.equal(original.html, false);
    w.voice.caption = { id: 2, utterance: 10, text: 'Back away', translation: 'Retreat', revision: 0, final: true };
    w.voice.previous = { id: 1, utterance: 9, text: 'Do not push', translation: 'Hold', revision: 3,
        final: true, ageSeconds: 4, remainingMs: 120 };
    packet();
    const newest = w.root.FindChildTraverse('DltVoiceCaption2Row');
    assert.equal(newest.main.text, 'Retreat');
    assert.equal(caption.text, 'Hold');
    assert(row.BHasClass('DltVoiceCaptionOlder'));
    w.holdBridge = true;
    w.step(7, 50);
    assert.equal(row.visible, false, 'old card expires locally while the newer card remains visible');
    assert.equal(newest.visible, true);
    delete w.voice.previous;
    w.holdBridge = true;
    w.step(14);
    assert.equal(newest.visible, false);
    w.holdBridge = false;
    delete w.voice.caption;
    w.destroy(local);
    w.step(60);
    assert.equal(packet().teammateSpeaking, null, 'unknown roster closes the gate');
});

test('new caption IDs push independent cards upward even during the same utterance', () => {
    const w = voiceWorld();
    const caption = (id, utterance, text, revision = 0) => ({id, utterance, text, final:true, revision, remainingMs:7200});
    const rows = () => w.root.FindChildTraverse('DltVoiceCaptions').children.map(row => row.captionId);

    w.voice = { enabled:true, caption:caption(10, 5, 'First callout') };
    w.step(12);
    const first = w.root.FindChildTraverse('DltVoiceCaption10Row');
    assert.deepEqual(rows(), [10]);
    w.voice.caption = caption(11, 5, 'Second callout');
    w.step(12);
    assert.deepEqual(rows(), [10, 11]);
    assert.equal(first.main.text, 'First callout');
    assert(first.BHasClass('DltVoiceCaptionOlder'));
    w.voice.caption = caption(11, 5, 'Second callout updated', 1);
    w.step(12);
    assert.deepEqual(rows(), [10, 11]);
    assert.equal(w.root.FindChildTraverse('DltVoiceCaption11').text, 'Second callout updated');

    w.voice.caption = caption(12, 6, 'Newest callout');
    w.step(12);
    assert.deepEqual(rows(), [11, 12]);
    assert.equal(first.IsValid(), false);
    w.voice.previous = caption(19, 5, 'Late result');
    w.step(12);
    assert.deepEqual(rows(), [19, 12], 'a recovered older turn inserts above the live card');
    w.voice.previous = caption(20, 4, 'Too old to displace these cards');
    w.step(12);
    assert.deepEqual(rows(), [19, 12]);
    w.voice.captionsAvailable = false;
    w.step(12);
    assert.deepEqual(rows(), []);
});

test('voice caption displays real waiting and fast states, and only formats escaped glossary text', () => {
    const w = voiceWorld();
    w.voice = {enabled:true, caption:{id:1, text:'Ult and Q.S.R.', final:true, revision:0, translationPhase:'waiting'}};
    w.step(18);
    const row = w.root.FindChildTraverse('DltVoiceCaption1Row');
    const main = w.root.FindChildTraverse('DltVoiceCaption1');
    const chip = w.root.FindChildTraverse('DltVoiceCaption1Chip');
    assert(row.BHasClass('DltVoiceCaption-waiting') && chip.visible);
    assert.equal(chip.text, '待译');
    assert.equal(w.root.FindChildTraverse('DltVoiceCaption1Language').text,'语音');
    w.voice.caption = {...w.voice.caption, revision:1, translationPhase:'fast',
        translation:'大招 <img src="x"> ultra & Q.S.R.', matchedTerms:['大招','ult','Q.S.R.','<img']};
    w.step(18);
    assert(row.BHasClass('DltVoiceCaption-fast') && chip.visible);
    assert.equal(chip.text, '快译');
    assert.equal(main.text, '<font color="#E2B566">大招</font> <font color="#E2B566">&lt;img</font> src=&quot;x&quot;&gt; ultra &amp; <font color="#E2B566">Q.S.R.</font>');
});

test('voice caption gives both lines a fixed reading width independent of the metadata', () => {
    const w = voiceWorld();
    const text = '先守住中路入口，等队友回来再一起开团。';
    w.voice = {enabled:true, caption:{id:1, text:'Hold the mid entrance and wait for the team.',
        translation:text, final:true, translationPhase:'fast', revision:1}};
    w.step(18);
    const main = w.root.FindChildTraverse('DltVoiceCaption1');
    const original = w.root.FindChildTraverse('DltVoiceCaption1Original');
    const chip = w.root.FindChildTraverse('DltVoiceCaption1Chip');
    assert.equal(main.text, text);
    assert.equal(main.GetParent(), original.GetParent());
    assert.notEqual(chip.GetParent(), main.GetParent());
    assert.equal(chip.GetParent().GetParent(), main.GetParent().GetParent());

    const css = fs.readFileSync(path.join(__dirname, '../mod/panorama/styles/dlt_chat.css'), 'utf8');
    const rule = selector => css.split(selector + ' {')[1].split('}')[0];
    assert.match(rule('#DltVoiceCaptions'), /horizontal-align:\s*center/);
    const toastCss = fs.readFileSync(path.join(__dirname, '../mod/panorama/styles/dlt_toast.css'), 'utf8');
    const bottomInset = rule('#DltVoiceCaptions').match(/margin-bottom:\s*\d+px/)[0];
    assert(toastCss.split('.DltTranslationToast {')[1].split('}')[0].includes(bottomInset));
    const width = selector => Number(rule(selector).match(/(?:^|\s)width:\s*(\d+)px/)[1]);
    assert(width('.DltVoiceCaptionText') >= 360 && width('.DltVoiceCaptionText') === width('.DltVoiceCaptionOriginal'));
    assert.equal(width('.DltVoiceCaptionText'), width('.DltVoiceCaptionBody'));
    assert(width('.DltVoiceCaptionRow') >= width('.DltVoiceCaptionBody') + width('.DltVoiceCaptionMeta') + 32);
});

test('voice test shows detection and translation stages before any subtitle exists', () => {
    const w = world();
    w.voice = { enabled: true, debug: { stage: 'voice-detected', speaking: true, device: 'vulkan', model: 'small-q5_1' } };
    w.step(18);
    const debug = w.root.FindChildTraverse('DltVoiceDebug');
    assert(debug.visible && debug.text.includes('检测到队友发言') && debug.text.includes('Vulkan'));
    assert.equal(w.root.FindChildTraverse('DltVoiceCaptions'), null);
    w.voice.debug = { stage: 'voice-asr-start', device: 'vulkan', model: 'small-q5_1', audioMs: 810 };
    w.step(7);
    assert(debug.text.includes('正在识别队友语音') && debug.text.includes('0.81 秒'));
    w.voice.debug = { stage: 'voice-control-error', device: 'vulkan', model: 'small-q5_1' };
    w.step(7);
    assert(debug.text.includes('语音进程通信异常'));
    delete w.voice.debug;
    w.step(7);
    assert.equal(debug.visible, false);
});
