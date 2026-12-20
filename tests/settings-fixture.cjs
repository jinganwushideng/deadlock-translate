// Serve only the settings bundles used by the actual page. Never serve HTML as a script.
const assets = new Set(['/app.js','/first-setup.js','/voice-settings.js','/style.css',
    '/settings-navigation.js','/settings-background.js','/settings-background.css']);
function settingsAsset(url) { return assets.has(url) ? url.slice(1) : 'index.html'; }
async function waitForAutoSave(page) {
    await page.evaluate(() => document.activeElement?.blur());
    await page.waitForFunction(() => /所有更改已保存|保存失败|填写有误/.test(document.querySelector('#autoSaveStatus').textContent));
    if (await page.locator('#autoSaveStatus').textContent() !== '所有更改已保存') throw new Error(await page.locator('#notice').textContent());
}
module.exports = {settingsAsset,waitForAutoSave};
