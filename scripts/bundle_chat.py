"""Assemble Panorama's single chat script without a module loader or eval."""
import re
from pathlib import Path
from textwrap import indent

OUTPUT = 'mod/panorama/scripts/dlt_chat.js'
INCLUDE = re.compile(r'^    // @chat ([a-z][a-z0-9-]*\.js)\n', re.MULTILINE)


def assemble(root: Path) -> str:
    folder = root / 'src/Panorama/Chat'
    entry = (folder/'main.js').read_text(encoding='utf-8-sig')
    modules = {file.name: file for file in folder.glob('*.js') if file.name != 'main.js'}
    order = INCLUDE.findall(entry)
    if not order or len(order) != len(set(order)):
        raise ValueError('Missing or duplicate @chat module in main.js')
    if set(order) != set(modules):
        raise ValueError('Unlisted or missing chat modules: ' + ', '.join(sorted(set(order) ^ set(modules))))

    def include(match):
        path = modules[match[1]]
        body = path.read_text(encoding='utf-8-sig')
        if not body.strip() or not body.endswith('\n'):
            raise ValueError(f'Empty module or missing final newline: {path.name}')
        # Preserve the adapter closure, declaration order and line boundaries.
        return indent(body, '    ')

    text = INCLUDE.sub(include, entry)
    if '@chat ' in text or text.count("var BUILD_ID = '__BUILD_ID__';") != 1:
        raise ValueError('Unresolved @chat include or missing BUILD_ID placeholder')
    return text
