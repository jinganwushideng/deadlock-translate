"""Refresh the checked-in hero correction data from a local Deadlock install.

Run build_hero_labels.py first to decode scripts/heroes.vdata_c. Windows ICU
provides Mandarin readings during this refresh only. The Bridge needs just JSON.
"""
import argparse
import ctypes as c
import hashlib
import json
from pathlib import Path
import re

from term_extensions import ALIASES, AMBIGUOUS_ALIASES, LEGACY_NAMES, AMBIGUOUS_LEGACY_NAMES


ROOT = Path(__file__).resolve().parents[1]
HAN = re.compile(r'[\u3400-\u9fff]{2,8}')
# Ordinary Chinese nouns and short literal phrases require a battle callout.
CONTEXT_ONLY_CHINESE = {
    '口袋', '青藤', '奇能', '悖论', '渡鸦', '门卫', '门侍', '大和', '雪鸮', '医生', '比利', '米娜', '佩吉',
}

# These experimental-hero nicknames are short enough to collide with ordinary
# Chinese words. Keep them in the hero correction index so homophones can be
# repaired, but require a game callout or an explicit hero context at runtime.
# The outgoing glossary applies the same context rule to the corresponding
# ambiguous aliases.
EXPLICIT_HERO_CONTEXT_ALIASES = {
    'Baba': {'婆婆'},
    'Violet': {'阿紫'},
    'Nurse Harrow': {'护士'},
    'Rat King': {'鼠王', '鼠鼠', '老鼠'},
}

# Hero Labs names are not always present in the installed playable roster.
# Keep their maintained Chinese display names in the correction catalog so the
# same outgoing/incoming alias behavior works before the game promotes them.
EXPERIMENTAL_HERO_TARGETS = {
    'Baba': '婆婆',
    'Violet': '阿紫',
    'Nurse Harrow': '亥芮护士',
    'Rat King': '鼠王',
}


def hero_aliases(name):
    explicit = EXPLICIT_HERO_CONTEXT_ALIASES.get(name, set())
    aliases = set(LEGACY_NAMES.get(name, [])) | set(ALIASES.get(name, []))
    aliases -= (AMBIGUOUS_ALIASES | AMBIGUOUS_LEGACY_NAMES) - explicit
    aliases = {
        alias for alias in aliases
        if (len(alias) >= 3 or alias in explicit) and HAN.fullmatch(alias)
    }
    return aliases, explicit


class Mandarin:
    def __enter__(self):
        self.library = c.CDLL('icu.dll')
        self.open = self.library.utrans_openU
        self.open.argtypes = [c.POINTER(c.c_uint16), c.c_int32, c.c_int, c.c_void_p, c.c_int32,
                              c.c_void_p, c.POINTER(c.c_int32)]
        self.open.restype = c.c_void_p
        self.close = self.library.utrans_close
        self.close.argtypes = [c.c_void_p]
        self.close.restype = None
        self.transliterate = self.library.utrans_transUChars
        self.transliterate.argtypes = [c.c_void_p, c.POINTER(c.c_uint16), c.POINTER(c.c_int32),
                                       c.c_int32, c.c_int32, c.POINTER(c.c_int32), c.POINTER(c.c_int32)]
        self.transliterate.restype = None
        name = 'Han-Latin'
        identifier = (c.c_uint16 * len(name))(*map(ord, name))
        status = c.c_int32()
        self.handle = self.open(identifier, len(name), 0, None, 0, None, c.byref(status))
        if not self.handle or status.value > 0:
            raise RuntimeError(f'Windows ICU Han-Latin is unavailable ({status.value})')
        return self

    def __exit__(self, *_):
        self.close(self.handle)

    def readings(self, text):
        capacity = 16 * len(text)
        buffer = (c.c_uint16 * capacity)(*map(ord, text))
        length = c.c_int32(len(text))
        limit = c.c_int32(len(text))
        status = c.c_int32()
        self.transliterate(self.handle, buffer, c.byref(length), capacity, 0, c.byref(limit), c.byref(status))
        if status.value > 0:
            raise RuntimeError(f'Windows ICU transliteration failed ({status.value})')
        return ''.join(map(chr, buffer[:length.value])).lower().split()


def source_fingerprints(game, hero_data):
    folder = game / 'game/citadel/resource/localization/citadel_gc_hero_names'
    files = [folder / f'citadel_gc_hero_names_{locale}.txt' for locale in ('english', 'schinese')]
    files.extend([hero_data, Path(__file__), ROOT / 'scripts/term_extensions.py'])
    return {p.name: hashlib.sha256(p.read_bytes().replace(b'\r\n', b'\n')).hexdigest() for p in files}


def ensure_catalog(game, hero_data, output):
    # Reuse the checked-in catalog only for the same decoded game and aliases.
    # Runtime clients never load ICU or need access to the game resources.
    sources = source_fingerprints(game, hero_data)
    if output.exists():
        cached = json.loads(output.read_text(encoding='utf-8-sig'))
        if cached.get('source') == sources and cached.get('heroes') and cached.get('syllables'):
            return
    build(game, hero_data, output)


def build(game, hero_data, output):
    from build_hero_labels import tokens
    sources = source_fingerprints(game, hero_data)
    names = game / 'game/citadel/resource/localization/citadel_gc_hero_names'
    english_path = names / 'citadel_gc_hero_names_english.txt'
    chinese_path = names / 'citadel_gc_hero_names_schinese.txt'
    english, chinese = tokens(english_path), tokens(chinese_path)
    # Some localized heroes are absent from the playable roster. Permit their
    # exact names in chat without using them for fuzzy edits or roster checks.
    localized = {
        name: chinese[token] for token, name in english.items()
        if re.fullmatch(r'hero_\w+:n', token) and not token.endswith(('_search:n', '_sort:n'))
        and token not in {'hero_targetdummy:n', 'hero_test:n', 'hero_genericperson:n'}
        and re.search(r'[\u3400-\u9fff]', chinese.get(token, '')) and '<' not in chinese[token]
    }
    parts = re.split(r'(?m)^\t(hero_\w+) =\s*$', hero_data.read_text(encoding='utf-8-sig'))
    heroes, hero_readings = [], set()
    with Mandarin() as mandarin:
        for index in range(1, len(parts), 2):
            key, body = parts[index:index + 2]
            properties = dict(re.findall(r'^\t\t(m_\w+) = (true|false|\d+)\s*$', body, re.M))
            name, target = english.get(key + ':n'), chinese.get(key + ':n')
            if not name or not target or not re.search(r'[\u3400-\u9fff]', target):
                continue
            if key in {'hero_targetdummy', 'hero_test', 'hero_genericperson'} or int(properties.get('m_HeroID', '0')) <= 0:
                continue
            flags = ('m_bDisabled', 'm_bInDevelopment', 'm_bLimitedTesting', 'm_bNeedsTesting')
            if any(properties.get(flag) != 'false' for flag in flags):
                continue
            aliases, explicit = hero_aliases(name)
            forms = []
            for word in sorted(aliases | {target}):
                if not HAN.fullmatch(word):
                    continue
                readings = mandarin.readings(word)
                if len(readings) != len(word) or any(re.search(r'[\u3400-\u9fff]', item) for item in readings):
                    raise ValueError(f'ICU has no complete reading for {name}: {word}')
                forms.append({'source': word, 'pinyin': '|'.join(readings),
                              'contextOnly': word in CONTEXT_ONLY_CHINESE or word in explicit})
                hero_readings.update(readings)
            heroes.append({'english': name, 'chinese': target, 'forms': forms})
        # Keep experimental Hero Labs names available even when the installed
        # game snapshot does not expose them as playable heroes yet.
        by_name = {hero['english'].casefold(): hero for hero in heroes}
        for name, target in EXPERIMENTAL_HERO_TARGETS.items():
            aliases, explicit = hero_aliases(name)
            hero = by_name.get(name.casefold())
            if hero is None:
                hero = {'english': name, 'chinese': target, 'forms': []}
                heroes.append(hero)
                by_name[name.casefold()] = hero
            existing = {form['source'] for form in hero['forms']}
            for word in sorted(aliases | {target}):
                if word in existing or not HAN.fullmatch(word):
                    continue
                readings = mandarin.readings(word)
                if len(readings) != len(word) or any(re.search(r'[\u3400-\u9fff]', item) for item in readings):
                    raise ValueError(f'ICU has no complete reading for {name}: {word}')
                hero['forms'].append({'source': word, 'pinyin': '|'.join(readings),
                                      'contextOnly': word in CONTEXT_ONLY_CHINESE or word in explicit})
                hero_readings.update(readings)
        if len(heroes) < 35 or len({hero['english'].lower() for hero in heroes}) != len(heroes):
            raise ValueError('The decoded playable roster is incomplete or contains duplicate names')
        characters = {}
        for point in range(0x3400, 0xA000):
            character = chr(point)
            reading = mandarin.readings(character)[0]
            if reading in hero_readings:
                characters.setdefault(reading, []).append(character)
    if source_fingerprints(game, hero_data) != sources:
        raise RuntimeError('Hero data changed during generation. Retry after the game update finishes.')
    data = {'source': sources,
            'localizedOnly': {k: v for k, v in sorted(localized.items()) if k.casefold() not in by_name},
            'heroes': sorted(heroes, key=lambda hero: hero['english'].lower()),
            'syllables': {reading: ''.join(chars) for reading, chars in sorted(characters.items())}}
    tmp = output.with_suffix('.json.tmp')
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2) + '\n', encoding='utf-8', newline='\n')
    tmp.replace(output)
    print(f'{len(heroes)} playable heroes; {sum(map(len, characters.values()))} matching Han readings')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--game', type=Path, required=True)
    parser.add_argument('--hero-data', type=Path, default=ROOT / 'artifacts/hero-label-build/hero-data-only.vdata')
    parser.add_argument('--output', type=Path, default=ROOT / 'src/Bridge/data/hero-correction.json')
    args = parser.parse_args()
    build(args.game, args.hero_data, args.output)
