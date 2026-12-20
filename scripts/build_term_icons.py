"""Generate the validated Panorama icons used by outgoing draft hints."""
import argparse
from collections import Counter
import hashlib
import json
import os
from pathlib import Path
import re

from vpk import Vpk

ROOT = Path(__file__).resolve().parents[1]
HERO_TOKENS = 'citadel_gc_hero_names/citadel_gc_hero_names_english.txt'
ITEM_TOKENS = 'citadel_gc_mod_names/citadel_gc_mod_names_english.txt'
ABILITY_TOKENS = 'citadel_heroes/citadel_heroes_english.txt'
IMAGE_PREFIX = 'file://{images}/'
RESOURCE_PREFIX = 's2r://panorama/images/'
IMAGE_PATH = re.compile(r'(?:[a-z0-9_-]+/)*[a-z0-9_-]+\.(?:png|psd|svg|vsvg|vtex)')

OBJECTIVE_IMAGES = {
    'Guardian': 'npcs/tier_1_boss.psd',
    'Walker': 'npcs/tier_2_boss.psd',
    'Patron': 'npcs/patron.psd',
    'Trooper': 'npcs/trooper.psd',
    'Urn': 'minimap/soul_jar_marker.psd',
    'Rejuvenator': 'minimap/rejuv_crystal.psd',
    'Rejuv': 'minimap/rejuv_crystal.psd',
}


def image_path(uri):
    if not isinstance(uri, str):
        return ''
    for prefix in (IMAGE_PREFIX, RESOURCE_PREFIX):
        if uri.startswith(prefix):
            candidate = uri[len(prefix):]
            return candidate if IMAGE_PATH.fullmatch(candidate) else ''
    return ''


def archive_has_icon(uri, archive):
    path = image_path(uri)
    if not path:
        return False
    stem, ext = path.rsplit('.', 1)
    if ext in ('vsvg', 'vtex'):
        asset = path + '_c'
    elif ext == 'svg':
        asset = stem + '.vsvg_c'
    else:
        asset = f'{stem}_{ext}.vtex_c'
    return 'panorama/images/' + asset in archive.entries


def sections(text):
    for section in re.finditer(r'(?ms)^\t(\w+) =\s*\{\s*(.*?)^\t\}', text):
        yield section.groups()


def field(block, key):
    value = re.search(rf'(?m)^\t\tm_str{key} = panorama:"([^"]+)"', block)
    return value[1] if value else ''


def write_catalog(entries, provenance):
    terms = json.loads((ROOT / 'src/Bridge/data/terms.json').read_text(encoding='utf-8'))
    names = {t['english'].casefold(): t['english'] for t in terms if t['kind'] == 'name' and t['english']}
    covered = names.keys() & entries.keys()
    missing = sorted((names[key] for key in names.keys() - entries.keys()), key=str.casefold)
    counts = Counter(entry['kind'] for entry in entries.values())
    provenance.update(heroes=counts['hero'], items=counts['item'], abilities=counts['ability'],
                      objectives=counts['term'], glossaryCanonicalNames=len(names),
                      glossaryNamesWithIcons=len(covered), missingNames=missing,
                      coveragePercent=round(len(covered) * 100 / len(names), 2) if names else 0)
    (ROOT / 'artifacts').mkdir(exist_ok=True)
    (ROOT / 'artifacts/term-icons-provenance.json').write_text(
        json.dumps(provenance, ensure_ascii=False, indent=2) + '\n', encoding='utf-8')
    (ROOT / 'src/Bridge/data/term-icons.json').write_text(
        json.dumps({'entries': dict(sorted(entries.items()))}, ensure_ascii=False, indent=2) + '\n',
        encoding='utf-8')
    print(f'TERM_ICONS={len(entries)} mode={provenance["mode"]}; {len(covered)}/{len(names)} glossary names')


def generate_online(game, archive, heroes, hero_resource, hero_names):
    from build_hero_labels import decode_data, tokens

    entries = {}

    def add(english, kind, *paths):
        if not english:
            return
        for uri in paths:
            if archive_has_icon(uri, archive):
                entries.setdefault(english.casefold(), {'icon': uri, 'kind': kind})
                return

    for token, block in sections(heroes):
        if not token.startswith('hero_') or token in ('hero_test', 'hero_genericperson', 'hero_targetdummy'):
            continue
        english = hero_names.get(token) or hero_names.get(token + ':n')
        add(english, 'hero', field(block, 'IconImageSmall'), field(block, 'MinimapImage'))

    folder = game / 'resource/localization'
    upgrades = tokens(folder / ITEM_TOKENS)
    skills = tokens(folder / ABILITY_TOKENS)
    ability_resource = archive.read('scripts/abilities.vdata_c')
    abilities = decode_data(ability_resource, 'ability').read_text(encoding='utf-8-sig')
    for token, block in sections(abilities):
        if token.startswith('upgrade_'):
            english = upgrades.get(token) or upgrades.get(token + ':n')
            add(english, 'item', field(block, 'ShopIconLarge'), field(block, 'AbilityImage'))
        elif token.startswith(('ability_', 'citadel_ability_')):
            localization_keys = (token, token + ':n', 'citadel_' + token, 'citadel_' + token + ':n')
            english = next((skills[key] for key in localization_keys if skills.get(key)), None)
            add(english, 'ability', field(block, 'AbilityImage'))

    for english, path in OBJECTIVE_IMAGES.items():
        add(english, 'term', IMAGE_PREFIX + path)

    # Existing game-side suggestions consume image-relative paths and lowercase English.
    draft = {english: entry['icon'][len(IMAGE_PREFIX):]
             for english, entry in entries.items() if entry['icon'].startswith(IMAGE_PREFIX)}
    (ROOT / 'artifacts/draft-icons.json').write_text(
        json.dumps(draft, sort_keys=True, separators=(',', ':')), encoding='utf-8')
    digest = lambda value: hashlib.sha256(value).hexdigest()
    write_catalog(entries, {
        'mode': 'full-game-vpk',
        'heroesSha256': digest(hero_resource),
        'abilitiesSha256': digest(ability_resource),
        'localizationSha256': {name: digest((folder / name).read_bytes())
                               for name in (HERO_TOKENS, ITEM_TOKENS, ABILITY_TOKENS)},
        'networkUsed': False,
    })


def generate_offline():
    # The bundled file was verified against the game's VPK. The offline mode
    # reuses its hero entries without guessing asset paths or requiring Steam.
    payload = json.loads((ROOT / 'src/Bridge/data/term-icons.json').read_text(encoding='utf-8'))
    entries = {english: entry for english, entry in payload['entries'].items()
               if entry.get('kind') == 'hero' and image_path(entry.get('icon'))}
    if not entries:
        raise RuntimeError('No bundled hero images found; run with a local game installation first')
    write_catalog(entries, {'mode': 'cached-heroes-only', 'networkUsed': False})


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--offline', action='store_true')
    args = parser.parse_args()
    game_path = os.environ.get('DEADLOCK_TRANSLATE_GAME')
    if args.offline or not game_path:
        generate_offline()
        return

    from build_hero_labels import decode_data, tokens

    game = Path(game_path) / 'game/citadel'
    archive = Vpk(game / 'pak01_dir.vpk')
    resource = archive.read('scripts/heroes.vdata_c')
    heroes = decode_data(resource, 'hero').read_text(encoding='utf-8-sig')
    hero_names = tokens(game / 'resource/localization' / HERO_TOKENS)
    generate_online(game, archive, heroes, resource, hero_names)


if __name__ == '__main__':
    main()
