const assert = require('node:assert/strict');
function encode(body) { return encodeURIComponent(JSON.stringify(body)); }
function read(url) {
    const m = /^https:\/\/(?:localhost|127\.0\.0\.1):17866\/(?:bridge|build-text)\/[^?#]+#dlt=([^?#]+)$/.exec(url);
    assert(m, 'Expected a data fragment on the paired loopback page');
    return JSON.parse(decodeURIComponent(m[1]));
}
async function submit(page, body) {
    const address = page.url();
    const count = await page.evaluate(() => history.length);
    if (await page.title() === 'DLT:probe') {
        await page.evaluate(() => {location.hash='dlt-check'});
        assert.equal(await page.title(),'DLT:ready');
    }
    await page.evaluate(packet => {location.hash='dlt='+packet}, encode(body));
    assert.equal(page.url(), address);
    assert.equal(await page.evaluate(() => history.length), count);
}
function simulate(window,location) {
    let handler;
    window.navigation = {addEventListener(name,fn){assert.equal(name,'navigate');handler=fn;}};
    return (suffix,cancelable=true)=>{
        const event={destination:{url:location.href+suffix},hashChange:true,cancelable,
            preventDefault(){this.defaultPrevented=true}};
        handler(event);
        assert.equal(!!event.defaultPrevented,cancelable);
    };
}
module.exports = {encode, read, submit, simulate};
