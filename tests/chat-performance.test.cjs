const fs = require('node:fs');
const assert = require('node:assert/strict');
const path = require('node:path');
const source = fs.readFileSync(path.resolve(__dirname, '../src/Panorama/Chat/performance.js'), 'utf8');
const state = {performanceBuckets:[], metrics:{}};
let time = 0;
const api = new Function('state', 'Date', source +
    '\nreturn {bucket:performanceBucket, stage:measureStage, finish:finishPerformance};')(state, {now:() => time});

const stages = ['readMaxMs', 'discoveryMaxMs', 'bridgeMaxMs', 'renderMaxMs'];
const snapshot = () => ({
    discoveryMaxMs:0, readMaxMs:0, renderMaxMs:0, bridgeMaxMs:0,
    windowMaxMs:0, windowSamples:0, slowCallbacks:0, deferredWork:0
});
const reference = new Map();
function sample() {
    const slot = Math.floor(time / 5000);
    if (!reference.has(slot)) reference.set(slot, snapshot());
    for (const k of reference.keys()) if (k < slot - 5 || k > slot) reference.delete(k);
    return reference.get(slot);
}
function check(elapsed) {
    api.finish(elapsed);
    const now = sample();
    now.windowSamples++;
    if (elapsed >= 8) now.slowCallbacks++;
    now.windowMaxMs = Math.max(now.windowMaxMs, elapsed);
    const expected = snapshot();
    for (const b of reference.values()) {
        for (const k in expected) expected[k] = k.endsWith('Ms') ? Math.max(expected[k], b[k]) : expected[k] + b[k];
    }
    assert.deepEqual(state.metrics.performance, expected);
    assert(state.performanceBuckets.length <= 6);
}
for (let i = 0; i < 36000; i++) {
    time += i % 541 === 540 ? 36100 : i % 4 === 0 ? 200 : 50;
    const prior = {...state.metrics.performance};
    const stage = stages[i % 4], duration = (i * 7) % 19;
    if (i % 7 === 0) {
        api.bucket().deferredWork++;
        sample().deferredWork++;
    }
    api.stage(stage, () => { time += duration; });
    const current = sample();
    current[stage] = Math.max(current[stage], duration);
    if (i) assert.deepEqual(state.metrics.performance, prior, 'only finished ticks can be reported');
    check(duration + i % 3);
}
time -= 12500;
reference.clear();
check(7);
assert.equal(state.metrics.performance.windowSamples, 1);
assert.throws(() => api.stage('renderMaxMs', () => {time += 12; throw Error('fixture');}), /fixture/);
sample().renderMaxMs = 12;
check(12);
console.log('PASS 36,000 frame samples, stages spanning slots, suspended clocks, rollback and exceptions');
