// Six five-second buckets. Only the newest one changes during a tick.
// Recombine the closed buckets when the slot changes, keeping the packet
// snapshot at the last completed tick even if a stage crosses a boundary.
var closedPerformance = null;
function emptyPerformance() {
    return { discoveryMaxMs: 0, readMaxMs: 0, renderMaxMs: 0, bridgeMaxMs: 0,
        windowMaxMs: 0, windowSamples: 0, slowCallbacks: 0, deferredWork: 0 };
}
function combinePerformance(out, a, b) {
    out.discoveryMaxMs = Math.max(a.discoveryMaxMs, b.discoveryMaxMs);
    out.readMaxMs = Math.max(a.readMaxMs, b.readMaxMs);
    out.renderMaxMs = Math.max(a.renderMaxMs, b.renderMaxMs);
    out.bridgeMaxMs = Math.max(a.bridgeMaxMs, b.bridgeMaxMs);
    out.windowMaxMs = Math.max(a.windowMaxMs, b.windowMaxMs);
    out.windowSamples = a.windowSamples + b.windowSamples;
    out.slowCallbacks = a.slowCallbacks + b.slowCallbacks;
    out.deferredWork = a.deferredWork + b.deferredWork;
}
function performanceBucket() {
    var slot = Math.floor(Date.now() / 5000), buckets = state.performanceBuckets;
    var last = buckets[buckets.length - 1];
    if (last && last.slot === slot) return last;
    // A wall-clock correction must not keep samples from a future slot.
    if (last && last.slot > slot) buckets.length = 0;
    while (buckets.length && buckets[0].slot < slot - 5) buckets.shift();
    closedPerformance = emptyPerformance();
    for (var i = 0; i < buckets.length; i++)
        combinePerformance(closedPerformance, closedPerformance, buckets[i]);
    var bucket = emptyPerformance();
    bucket.slot = slot;
    buckets.push(bucket);
    return bucket;
}
function measureStage(name, fn) {
    var at = Date.now();
    try { return fn(); } finally { var bucket = performanceBucket(); bucket[name] = Math.max(bucket[name], Date.now() - at); }
}
function finishPerformance(elapsed) {
    var bucket = performanceBucket(); bucket.windowMaxMs = Math.max(bucket.windowMaxMs, elapsed); bucket.windowSamples++;
    if (elapsed >= 8) bucket.slowCallbacks++;
    if (!state.metrics.performance) state.metrics.performance = emptyPerformance();
    combinePerformance(state.metrics.performance, closedPerformance, bucket);
}
