const assert = require('node:assert/strict');

function attach(w) {
    const P = w.Panel.prototype;
    P.SetHasClass = function (name, on) { if (on) this.AddClass(name); else this.RemoveClass(name); };
    P.SetImage = function (url) { this.image = url; };
    P.SetAcceptsFocus = function (on) { this.acceptsFocus = on; };
    P.SetAcceptsInput = function (on) { this.acceptsInput = on; };
    P.MoveChildBefore = function (child, anchor) {
        assert.equal(child.parent, this);
        assert.equal(anchor.parent, this);
        this.children.splice(this.children.indexOf(child), 1);
        this.children.splice(this.children.indexOf(anchor), 0, child);
    };
    w.controls = new w.Panel('ChatControls', w.ctx);
    w.ctx.children.splice(w.ctx.children.indexOf(w.input), 1);
    w.controls.children.push(w.input);
    w.input.parent = w.controls;
    w.urls = [];
    const set = P.SetURL;
    P.SetURL = function (url) {
        w.urls.push(url);
        assert(!url.includes('?'));
        return set.call(this, url);
    };
}

function shown(w) {
    const host = w.ctx.FindChildTraverse('DltTermHints');
    if (!host?.visible) return [];
    assert.equal(host.parent, w.controls.parent);
    assert.equal(host.parent.children.indexOf(host) + 1, host.parent.children.indexOf(w.controls));
    function inspect(panel) {
        assert.equal(panel.hittest, false);
        assert.equal(panel.hittestchildren, false);
        assert.equal(panel.acceptsFocus, false);
        assert.equal(panel.acceptsInput, false);
        panel.children.forEach(inspect);
    }
    inspect(host);
    return host.children.filter(row => row.visible).flatMap(row => row.children.filter(card => card.visible).map(card => {
        const [icon, fallback, copy] = card.children;
        return [copy.children.filter(label => label.visible).map(label => {
            assert.equal(label.html, false);
            return label.text;
        }), icon.visible ? icon.image : fallback.text];
    }));
}

module.exports = {attach, shown};
