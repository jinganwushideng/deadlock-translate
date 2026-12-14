const fs = require('node:fs');
const path = require('node:path');

const webRoot = path.join(__dirname, '..', 'src', 'Bridge', 'wwwroot');
const contentTypes = new Map([
    ['.css', 'text/css; charset=utf-8'],
    ['.html', 'text/html; charset=utf-8'],
    ['.js', 'text/javascript; charset=utf-8'],
    ['.json', 'application/json; charset=utf-8'],
    ['.png', 'image/png']
]);

function serveSettingsPage(pathname, response) {
    const isSettingsRoute = pathname === '/' || /^\/in-game\/[^/]+$/.test(pathname);
    const asset = isSettingsRoute ? 'index.html' : pathname.slice(1);
    const file = path.join(webRoot, asset);
    const contentType = contentTypes.get(path.extname(asset));
    if (!/^[a-z0-9][a-z0-9.-]*$/i.test(asset) || !contentType || !fs.statSync(file, {throwIfNoEntry: false})?.isFile()) {
        response.writeHead(404);
        response.end();
        return;
    }
    response.setHeader('Content-Type', contentType);
    response.end(fs.readFileSync(file));
}

module.exports = {serveSettingsPage};
