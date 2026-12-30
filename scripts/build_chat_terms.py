"""Build bounded chat hints from authored terms and (optionally) one's own client.

No network access or user configuration. The generated TSV stays in artifacts/.
Only the shared VPK reader and the existing resource decoder touch game assets.
"""

import argparse
import hashlib
import json
import os
import re
import tempfile
import unicodedata
from pathlib import Path
from collections import defaultdict
from functools import lru_cache

from build_hero_labels import decode_data
from vpk import Vpk

ROOT = Path(__file__).resolve().parents[1]
BRIDGE = ROOT / "src/Bridge"
OUTPUT = ROOT / "artifacts/chat"


def ltext(path):
    return path.read_text(encoding="utf-8-sig")


def ljson(path):
    return json.loads(ltext(path))


def clean(s):
    return re.sub(
        r"\s+",
        " ",
        unicodedata.normalize("NFC", str(s))
        .replace("\u200b", "")
        .replace("\xad", "")
        .replace("\ufeff", "")
        .replace("\xa0", " ")
        .replace("’", "'")
        .strip(),
    )


def norm(s):
    return unicodedata.normalize("NFKC", clean(s)).lower()


def uniq(li, other=()):
    seen = {norm(t) for t in other}
    out = []
    for t in li:
        t = clean(t)
        if t and norm(t) not in seen:
            out.append(t)
            seen.add(norm(t))
    return out


def han(s):
    return bool(re.search(r"[\u3400-\u9fff]", s))


def ok(s):
    return 0 < len(s) < 80 and not re.search(r"[{}<>#%\\|]|\[\w+\]|[\r\n]|[^\S ]", s)


def label(s):
    return clean(re.sub(r"<[^<>]*>", "", s).replace('\\"', '"').replace("\\n", " "))


def useful(v):
    return ok(v) and not re.search(r"^(?:!+|[.:?]+|[-_<> \d.+]+)$", v)


def safe_pair(en, zh):
    return useful(en) and useful(zh) and han(zh) and bool(re.search("[A-Za-z]", en)) and en != zh


names = dict(
    english="英语",
    schinese="简体中文",
    tchinese="繁体中文",
    russian="俄语",
    koreana="韩语",
    japanese="日语",
    spanish="西班牙语",
    latam="拉美西语",
    french="法语",
    german="德语",
    thai="泰语",
    vietnamese="越南语",
    brazilian="巴西葡语",
    portuguese="葡萄牙语",
    turkish="土耳其语",
    polish="波兰语",
    ukrainian="乌克兰语",
    czech="捷克语",
    italian="意大利语",
    indonesian="印尼语",
    bulgarian="保加利亚语",
    danish="丹麦语",
    dutch="荷兰语",
    finnish="芬兰语",
    greek="希腊语",
    hungarian="匈牙利语",
    norwegian="挪威语",
    romanian="罗马尼亚语",
    swedish="瑞典语",
)


def add_alias(r, al):
    r["aliases"] = uniq(r["aliases"] + al, [r["term"], r["zh"], r["english"]])


CALLOUTS = {
    "engage now!": (
        "现在开团",
        [
            "开打",
            "开团吧",
            "开团了",
            "开了打",
            "可以开团",
            "能开了",
            "可以打了",
            "现在打",
            "现在开",
            "打吧",
            "接团",
            "马上开打",
            "开他们",
            "fight now",
            "engage",
            "start fight",
            "go now",
            "take fight",
            "take the fight",
        ],
    ),
    "don't start mid boss.": (
        "别打中区头目",
        [
            "不要打中区头目",
            "别开中区头目",
            "不要开中区头目",
            "先别打中区头目",
            "别打大龙",
            "别开大龙",
            "别打boss",
            "别开boss",
            "no boss",
            "dont do mid boss",
            "dont start boss",
            "don't start boss",
            "don't start mid-boss",
            "don't do mid boss",
            "don't hit boss",
            "no mb",
            "dont do mb",
        ],
    ),
    "let's do mid boss.": (
        "打中区头目",
        [
            "开中区头目",
            "打boss",
            "打头目",
            "打中区",
            "开大龙",
            "do mb",
            "go mb",
            "start mb",
            "start boss",
            "do boss",
            "go boss",
            "打中boss",
            "开中立首领",
            "打中路大怪",
            "打中区头目吧",
            "do midboss",
            "do mid-boss",
            "lets do midboss",
        ],
    ),
    "two down, let's do mid boss.": (
        "对面倒了两个，打中区头目",
        ["他们死了两个，可以打头目", "two down do boss", "2 down do mb"],
    ),
    "they're doing mid boss.": (
        "他们在打中区头目",
        [
            "对面在打中区头目",
            "对面开头目了",
            "对面在打大龙",
            "对面在打boss",
            "对面在打头目",
            "他们在打boss",
            "they on boss",
            "they on mb",
            "theyre doing boss",
            "they are doing midboss",
            "theyre doing mb",
            "they're on mb",
            "they're on boss",
        ],
    ),
    "they're doing mid boss, come steal it!": (
        "他们在打中区头目，快来抢",
        ["快来抢头目", "抢大龙", "come steal boss"],
    ),
    "my bad.": ("抱歉，我的锅", ["不好意思我的锅"]),
    "we need anti-heal.": (
        "我们需要减疗",
        [
            "出减疗",
            "来个减疗",
            "买减疗",
            "补个减疗",
            "需要减疗",
            "need anti heal",
            "need anti-heal",
        ],
    ),
    "swap lanes.": ("换线", ["换路", "换个线", "swap lane", "lane swap please"]),
    "don't go in one by one.": ("别一个个上", ["不要一个一个去送"]),
    "secure the rejuvenator.": ("确保拿到复生石", ["拿稳复生石", "抢到复生石"]),
    "he has no ult.": (
        "他没大招",
        ["他没有大", "他没大了", "he no ult", "he has no ult", "his ult down"],
    ),
    "she has no ult.": (
        "她没大招",
        ["她没有大", "她没大了", "she no ult", "she has no ult", "her ult down"],
    ),
    "my ult is down.": (
        "我没大招",
        [
            "我没有大",
            "我大还没好",
            "我大招还在冷却",
            "my ult down",
            "my ult on cd",
            "my ult is on cd",
        ],
    ),
    "don't fight.": (
        "不要打",
        [
            "先别接团",
            "不要接团",
            "不要打团",
            "不要开打",
            "不要打架",
            "先不要打",
            "先不打",
            "先不开",
            "别打架",
            "不要开",
            "不能打",
            "别开打",
            "别开团了",
            "别接",
            "别打团",
            "do not fight",
            "do not engage",
            "别打了",
            "别接团",
            "别打",
            "dont take fight",
        ],
    ),
    "don't run the urn.": ("别运灵瓮", ["不要运灵瓮", "别跑罐", "别送罐子", "先别拿瓮"]),
    "escort the urn carrier.": ("护送运瓮的人", ["保一下运罐的", "保运瓮的", "护送运瓮人"]),
    "i'll run the urn.": ("我来运灵瓮", ["我去运瓮", "我去运灵瓮", "我送罐子", "ill run the urn"]),
    "intercept the urn.": ("拦截运瓮的人", ["截瓮", "拦住运罐子的", "拦一下瓮"]),
    "peel for me!": (
        "帮我赶走贴身的敌人",
        ["帮我拆火", "帮我解围", "保一下我", "peel pls", "peel for me"],
    ),
    "group up and push.": ("集合推进", ["抱团一起推", "抱团往前推"]),
    "fall back!": ("先撤退", ["快退", "后撤", "撤了", "b b b", "大家先撤"]),
    "wait for my ult.": (
        "等我大招",
        ["等我大好", "等我有大", "等我大转好", "wait my ult", "wait my r", "wait 4 ult"],
    ),
    "don't engage yet, wait for my ult.": (
        "别开，等我大",
        ["别打等我大", "等我大好了再打", "先别上等我大", "先别开，等我大招"],
    ),
}

PHRASE_ALIASES = {
    "midboss": "mid-boss",
    "start midboss": "let's do mid boss",
    "dont start boss": "don't start mid boss",
    "dont fight": "don't fight",
    "dont engage": "don't engage yet",
    "don't engage": "don't engage yet",
    "ayt": "aight",
    "mid boss": "mid-boss",
    "rejuve": "rejuv",
    "sinners sacrifice": "sinner's sacrifice",
    "thx": "ty",
    "ggez": "gg ez",
    "tyvm": "tysm",
    "gg wp": "ggwp",
    "gl hf": "glhf",
    "lmb": "m1",
    "rmb": "m2",
    "lm": "light melee",
    "hm": "heavy melee",
    "ulti": "ult",
    "dc": "dc",
    "1 sec": "one sec",
    "oomw": "omw",
    "w8 me": "wait for me",
    "grn lane": "greenwich",
    "secret shop": "secret shop",
    "yellow lane": "york",
    "green lane": "greenwich",
    "blue lane": "broadway",
    "shoot souls": "shoot the orb",
    "zipline boost": "zip boost",
    "do mid boss": "let's do mid boss",
    "escort urn": "escort the urn carrier",
    "deliver urn": "run urn",
    "neutral camp": "camp",
    "neutral camps": "camp",
    "jungle camps": "camp",
    "take rejuv": "secure the rejuvenator",
    "secure rejuv": "secure the rejuvenator",
    "steal rejuv": "steal the rejuvenator",
    "one more": "one more",
    "dont hit rejuv": "don't hit rejuv yet",
}

PHRASE_SENSES = {
    "don't start boss": "don't start mid boss",
    "don't chase": "don't chase",
    "don't ult": "don't ult",
    "no ulti": "no ult",
    "i have ult": "my ult is ready",
    "i'm low": "i'm low",
    "end now": "end now",
    "on me": "on me",
    "split push": "split push",
    "counter gank": "countergank",
    "throw": "throw",
    "clutch": "clutch",
    "carry": "carry",
    "toxic": "toxic",
    "lifesteal": "life steal",
    "bullet lifesteal": "bullet lifesteal",
    "spirit lifesteal": "spirit lifesteal",
    "anti heal": "antiheal",
    "don't engage": "don't engage yet",
}

PREFERRED_SENSES = {
    "g2g": "got to go",
    "gtg": "got to go",
    "cc": "crowd control",
    "ns": "nice shot",
    "gg": "good game",
    "g g": "good game",
    "e z": "easy",
    "cd": "cooldown",
    "lol": "laughing out loud",
    "wp": "well played",
    "afk": "away from keyboard",
    "n1": "nice / nice one",
    "ty": "thank you",
    "pls": "please",
    "plz": "please",
    "ez": "easy",
}

ABBREVIATION_MEANINGS = {
    "mb": "my bad",
    "cc": "crowd control",
    "gtg": "got to go",
    "lol": "laughing out loud",
    "ff": "forfeit",
    "gl": "good luck",
    "rn": "right now",
    "nt": "nice try",
    "ap": "ability points",
    "cs": "creep score",
    "ult": "ultimate ability",
    "cd": "cooldown",
    "hp": "health points / hit points",
    "hm": "heavy melee",
    "bg": "bad game",
    "k": "okay",
    "gg": "good game",
    "ez": "easy",
    "btw": "by the way",
    "yw": "you're welcome",
    "wp": "well played",
    "gf": "good fight",
    "ty": "thank you",
}


def build_rows(game):
    """Add the same authored terms whether or not client labels are available."""
    results = []

    def put(section, cat, term, zh, full="", aliases=(), curated=False, flag="", **extra):
        term = clean(term)
        zh = clean(zh)
        full = clean(full)
        if not term or not zh:
            raise ValueError(f"Missing term or reading in {section}/{cat}")
        if isinstance(aliases, str):
            aliases = aliases.split("~")

        r = dict(
            section=section,
            category=cat,
            term=term,
            zh=zh,
            english=full if norm(full) != norm(term) else "",
            aliases=uniq(aliases, [term, zh, full]),
            curated=curated,
            flag=flag,
        )
        r.update({k: v for k, v in extra.items() if v})
        results.append(r)
        return r

    if game:
        tokens = game_tokens(game)
        game_names = read_roster(game, tokens, put)
        labels = add_game_labels(tokens, game_names, put)
        add_existing_glossary(game_names, labels, results, put)
    else:
        tokens = None
        add_repository_names(put)
    add_tactics(put)
    if game:
        add_item_abbreviations(game_names, results, put)
    add_community(put)
    refine_terms(results, tokens)
    return merge_rows(results)


def localization_path(game, k, locale):
    return game / "resource/localization" / ("citadel_" + k) / f"citadel_{k}_{locale}.txt"


def game_tokens(game):
    @lru_cache(maxsize=128)
    def tokens(k, locale="english"):
        raw = localization_path(game, k, locale).read_bytes()
        text = raw.decode("utf-16" if raw.startswith((b"\xff\xfe", b"\xfe\xff")) else "utf-8-sig")
        return dict(re.findall(r'^\s*"([^"\n]+)"\s+"((?:\\.|[^"\\])*)"', text, re.M))

    return tokens


def read_roster(game, tokens, put):
    def token_path(k, locale="english"):
        return localization_path(game, k, locale)

    archive = Vpk(game / "pak01_dir.vpk")

    def blocks(k):
        s = ltext(decode_data(archive.read("scripts/" + k + ".vdata_c"), "chat-" + k))
        return dict(re.findall(r"^\t(\w+) =\s*\n\t\{\s*\n(.*?)^\t\}\s*$", s, re.M | re.S))

    def attrs(d):
        return {k: dict(re.findall(r'^\t\t(\w+) = "?([^"\n]+)"?$', b, re.M)) for k, b in d.items()}

    h = blocks("heroes")
    a = blocks("abilities")
    hero_attrs = attrs(h)
    ability_attrs = attrs(a)

    def active_hero(k, row):
        return (
            k.startswith("hero_")
            and k not in {"hero_targetdummy", "hero_test", "hero_genericperson"}
            and int(row.get("m_HeroID", "0")) > 0
            and all(
                row.get("m_b" + f) == "false"
                for f in ["Disabled", "InDevelopment", "LimitedTesting", "NeedsTesting"]
            )
        )

    active = {k: v for k, v in hero_attrs.items() if active_hero(k, v)}
    mods = {k: v for k, v in ability_attrs.items() if k.startswith("upgrade_")}

    # Match only playable signatures and localized short names. Exclude voice lines and descriptions.
    def translations(k, id, en, zh):
        d = {}
        for locname in names:
            if locname in ("english", "schinese") or not token_path(k, locname).is_file():
                continue
            x = label(re.sub(r"^#\|[a-z]+\|#", "", tokens(k, locname).get(id, "")))
            if (
                useful(x)
                and x not in (en, zh)
                and not x.startswith("[english]")
                and len(x) < 70
                and not re.search(r"(?:_desc|^#|^\$|^[0-9]+$)", x)
            ):
                d[locname] = x
        return d

    def localized_pair(n, key, f):
        e, z = tokens(f), tokens(f, "schinese")
        return e.get(n, "").strip(), z.get(n, "").strip(), e.get(key, "").strip(), z.get(key, "").strip()

    def keywords(raw, name):
        if not raw:
            return []
        if raw.lower().startswith(name.lower()):
            raw = raw[len(name) :].strip()
        return uniq(
            [
                i
                for i in re.split(r"[,/;，、\s]+", raw)
                if 1 < len(i) < 22 and re.fullmatch(r"[A-Za-z0-9一-鿿\-+.'’&]+", i) and not i.isdigit()
            ],
            [name],
        )

    def english_keywords(raw, en):
        if raw.lower().startswith(en.lower()):
            raw = raw[len(en) :].strip()
        return uniq(re.findall(r"\b[A-Z0-9]{2,8}\b|\b[A-Z][a-z]{1,10}(?: [A-Z][a-z]{1,12})+\b", raw), [en])

    game_section = "Deadlock"
    game_names = defaultdict(list)

    def register(r):
        game_names[norm(r["term"])].append(r)

        return r

    roster = [
        (key, row)
        for key, row in hero_attrs.items()
        if key in active
        or (
            key.startswith("hero_")
            and row.get("m_bDisabled") == "false"
            and row.get("m_bInDevelopment") == "true"
            and row.get("m_bNeedsTesting") == "false"
            and row.get("m_eHeroDevelopmentState") == "EHeroDevState_Release"
            and int(row.get("m_HeroID", "0")) > 0
        )
    ]
    roster.sort(key=lambda x: tokens("gc_hero_names").get(x[0] + ":n", ""))
    slot_names = set()
    for key, row in roster:
        folder = "gc_hero_names"
        id = key + ":n"
        en, zh, a0, b0 = localized_pair(id, key + "_search:n", folder)
        if not safe_pair(en, zh):
            continue
        meta = key not in active
        flag = (
            "版本限定"
            if meta
            else (
                "多义"
                if norm(en)
                in {
                    "pocket",
                    "ivy",
                    "warden",
                    "dynamo",
                    "silver",
                    "seven",
                    "paradox",
                    "graves",
                    "rem",
                    "shiv",
                    "lash",
                    "haze",
                    "wraith",
                    "mirage",
                    "viscous",
                    "baba",
                    "violet",
                    "drifter",
                    "the doorman",
                    "rat king",
                    "victor",
                }
                else ""
            )
        )

        search = uniq(keywords(b0, zh) + english_keywords(a0, en), [en, zh])
        register(
            put(
                game_section,
                "英雄",
                en,
                zh,
                flag=flag,
                key=id,
                heroId=int(row["m_HeroID"]),
                lookup=search,
                local=translations(folder, id, en, zh),
            )
        )

        slots = re.findall(r'^\s+ESlot_Signature_(\d+) = "([^"]+)"', h[key], re.M)
        if not slots:
            continue
        for i, token in slots:
            if i not in "1234" or len(i) != 1:
                continue
            skill = label(tokens("heroes").get(token, ""))
            chs = label(tokens("heroes", "schinese").get(token, ""))
            if not safe_pair(skill, chs):
                continue
            slot_names.add(token)
            acts = [
                en + " " + i,
                zh + i + "技能",
                en + " skill " + i,
                zh + " " + i,
                zh + ["", "一", "二", "三", "四"][int(i)] + "技能",
            ]
            if i == "4":
                acts += [zh + "大招", en + " ult", zh + "大", en + " ultimate"]
            register(
                put(
                    game_section,
                    "英雄技能",
                    skill,
                    chs,
                    aliases=acts,
                    flag="版本限定" if meta else "需语境" if len(skill.split()) == 1 else "",
                    key=token,
                    hero=en,
                    heroZh=zh,
                    slot=int(i),
                    local=translations("heroes", token, skill, chs),
                )
            )
    # Name files contain extra entries for retired items and the seasonal event. Preserve flags.
    for folder in ["gc_mod_names", "christmas_items"]:
        e = tokens(folder)
        for key in e:
            if not re.fullmatch("upgrade_[a-z0-9_]+", key, re.I) or key.endswith(("_search", "_sort")):
                continue
            season = folder == "christmas_items"
            if season and key not in mods:
                continue
            en, zh, a0, b0 = localized_pair(key, key + "_search", folder)
            if not safe_pair(en, zh):
                continue
            meta = mods.get(key, {})
            inactive = not meta or meta.get("m_bDisabled") in ("true", "1")
            tier = meta.get("m_iItemTier", "")[-1:]

            search = uniq(english_keywords(a0, en) + keywords(b0, zh), [en, zh])
            register(
                put(
                    game_section,
                    "节庆物品" if season else "旧版装备" if inactive else "装备",
                    en,
                    zh,
                    flag="旧称"
                    if inactive
                    else "版本限定"
                    if season or tier == "5"
                    else "需语境"
                    if len(en.split()) == 1
                    else "",
                    key=key,
                    lookup=search,
                    local=translations(folder, key, en, zh),
                )
            )
    for key, en in tokens("heroes").items():
        if (
            not re.fullmatch("(?:citadel_)?ability_[a-zA-Z0-9_]+", key)
            or key in slot_names
            or key + "_desc" not in tokens("heroes")
        ):
            continue
        zh = label(tokens("heroes", "schinese").get(key, ""))
        if not safe_pair(en, zh) or norm(en) in game_names:
            continue
        register(
            put(
                game_section,
                "附加技能",
                en,
                zh,
                flag="版本限定",
                key=key,
                local=translations("heroes", key, en, zh),
            )
        )

    return game_names


def add_game_labels(tokens, game_names, put):
    game_section = "Deadlock"
    # Additional localization tokens are aliases if two gameplay screens use the same pair.
    labels = {}

    def add_label(k, cat, token, en, zh, flag="", **extra):
        en, zh = label(en), label(zh)
        if not safe_pair(en, zh):
            return
        if not useful(en) or re.search(r"(?:\{|\}|#|http[s:]|\.vmap|^\$|[\[\]])", en + zh):
            return
        if cat in ["属性", "状态", "技能机制", "战斗统计", "装备标签"] and (
            len(en) > 38 or len(zh) > 23 or len(en.split()) > 6 or en[-1] in "!?.,:"
        ):
            return
        key = (norm(en).rstrip("!.,? "), norm(zh).rstrip("！。！.?,？ "))
        if key in labels:
            return
        if norm(en) in game_names and any(norm(zh) == norm(r["zh"]) for r in game_names[norm(en)]):
            return
        if (
            key[0]
            in {
                "test",
                "unknown",
                "none",
                "tooltip",
                "name",
                "label",
                "test hero",
                "unit",
                "ok",
                "type",
                "on",
                "off",
                "yes",
                "no",
                "fps test",
                "true",
                "false",
                "missing translation",
                "player",
                "your hero",
                "target",
                "you",
                "enemy hero",
                "accept",
                "confirm",
                "cancel",
                "player name",
                "playername",
            }
            and cat != "轮盘与信号"
        ):
            return
        if re.search(
            r"\b(?:debug|example text|placeholder|undefined|temp|do not use|test123|deprecated)\b|未使用|占位符",
            en + " " + zh,
            re.I,
        ):
            return
        if ("purple" in norm(en) or "purple" in token.lower()) and cat in {"地图与目标", "轮盘与信号"}:
            flag = "旧称"

        if len(en.split()) == 1 and cat not in ("段位", "轮盘与信号") and not flag:
            flag = "需语境"
        r = put(game_section, cat, en, zh, flag=flag, key=token, table=k, **extra)
        labels[key] = r

    for section in ["attributes", "main", "heroes", "mods", "christmas_items"]:
        e, z = tokens(section), tokens(section, "schinese")
        for key, v in e.items():
            if key not in z or not v or not z[key]:
                continue
            x = key.lower()
            t = x.removeprefix("citadel_")
            en, zh = map(label, (v, z[key]))
            cat = ""
            if not safe_pair(en, zh) or len(en) > 53 or len(zh) > 33:
                continue
            if section == "main":
                if t.startswith(("chatwheel_message_", "ping_", "chatwheel_label_")):
                    cat = "轮盘与信号"
                elif re.fullmatch("ranks_(rank)?[0-9]+", t):
                    cat = "段位"
                elif t.startswith(
                    (
                        "lanename",
                        "lanecolor",
                        "map_district",
                        "objective_",
                        "neutral_",
                        "attackerclass_",
                        "miniboss_",
                        "boss_",
                        "teamname",
                        "teams_",
                        "patron_",
                    )
                ):
                    cat = "地图与目标"
                elif t.startswith(
                    (
                        "combatlog_",
                        "graphType_".lower(),
                        "lanestats_",
                        "shopstats_",
                        "citadelherostats_",
                        "scoreboard_",
                        "matchdetails_",
                        "guntag_",
                    )
                ):
                    cat = "战斗统计"
                elif t.startswith(
                    (
                        "citadelshopfilter",
                        "citadelcomponentgroup_",
                        "eshopfilterstatus",
                        "modbonus_",
                        "shopfilter_",
                        "shop_",
                        "item_",
                        "herobuilds_category",
                        "herobuilds_sort",
                        "herobuilds_tag",
                    )
                ):
                    cat = "装备标签"
                elif t.startswith(("ability_", "abilitybuttonhint_", "modifier_")):
                    cat = "技能机制"
                elif t.startswith(
                    (
                        "matchinfo_mode",
                        "party_status",
                        "partyfindmatch_",
                        "chat_channel",
                        "play_",
                        "streetbrawl_",
                        "ranked_season",
                        "rosterMode_party".lower(),
                        "rank_",
                    )
                ):
                    cat = "模式与组队"
                elif (
                    t.startswith("hud_")
                    and len(en) < 27
                    and len(en.split()) <= 4
                    and re.search(
                        "heal|parry|killed|rejuv|death|soul|damage|melee|regen|camp|deny|denied|kill|stamina|level|vault|patron|zipline|guardian|walker|dash|bridge|ability|reviv|dash|ammo|urn|shrine|respawn",
                        t,
                    )
                ):
                    cat = "战斗统计"
                if x.endswith(("_tooltip", "_description", "_desc", "_search", "_title_short")):
                    continue
            elif section == "attributes":
                if x.startswith(
                    ("modifier_state", "modifier_", "activemodifier_", "citadel_modifier")
                ) and not x.endswith(("_desc", "_description")):
                    cat = "状态"
                elif x.endswith(("_label", "_statname", "_shortname", "_displayname")) or x.startswith(
                    ("statdesc_", "attribute_", "inlineattribute_", "abilityproperty_")
                ):
                    cat = "属性"
            elif section in ("heroes", "mods", "christmas_items"):
                if x.endswith(("_desc", "_description", "_quip", "_header", "_search", "_tooltip")):
                    continue
                if re.search("modifier_|/modifier|/buff|/debuff|^status_", x) and len(en) < 29:
                    cat = "状态"
                elif x.endswith(("_postvalue_label", "_statname", "_property_label")):
                    cat = "属性"
                elif ("_herotag_" in x or t.startswith("abilitybuttonhint_")) and len(en) < 25:
                    cat = "技能机制"
            if cat:
                opts = {}
                if cat == "段位":
                    if not t.startswith("ranks_rank"):
                        opts.update(flag="旧称")
                add_label(section, cat, key, en, zh, **opts)
    return labels


def add_existing_glossary(game_names, labels, results, put):
    game_section = "Deadlock"

    def register(r):
        game_names[norm(r["term"])].append(r)
        return r

    # Name variants attach to one meaning. Do not make a separate card for every locale.
    aliases = ljson(BRIDGE / "data/hero-correction.json")["heroes"]
    for hero in aliases:
        for r in game_names.get(norm(hero["english"]), []):
            if r["category"] != "英雄":
                continue
            add_alias(r, [f["source"] for f in hero["forms"]])
            r["contextForms"] = uniq([f["source"] for f in hero["forms"] if f.get("contextOnly")])
            if r["contextForms"] and not r["flag"]:
                r["flag"] = "需语境"

    # Fill named objectives and keep historical roster labels apart.
    for en, zh in (
        ("Guardian", "卫士"),
        ("Base Guardians", "基地卫士"),
        ("Patron", "守护神"),
        ("Rejuvenator", "复生石"),
        ("Temple Guardian", "圣殿卫士"),
        ("Trooper", "步兵"),
        ("Walker", "机甲"),
        ("Urn", "灵瓮"),
    ):
        match = next((r for r in results if norm(r["term"]) == norm(en) and r["zh"] == zh), None)
        if not match:
            match = put(game_section, "地图与目标", en, zh, flag="需语境")
        register(match)
    # Existing project glossary aliases.
    for en, zh in sorted(
        set(
            (x["english"], x["target"])
            for x in ljson(BRIDGE / "data/terms.json")
            if x["kind"] == "name" and norm(x["english"]) not in game_names
        )
    ):
        register(
            put(
                game_section,
                "旧版名称",
                en,
                zh,
                flag="旧称",
            )
        )

    terms = ljson(BRIDGE / "data/terms.json")

    def is_russian(x):
        return bool(re.search("[А-Яа-яёЁ]", x))

    for term in terms:
        src, en, zh = map(clean, [term["source"], term.get("english", ""), term["target"]])
        if term["kind"] == "name":
            cand = game_names.get(norm(en), [])
            cand = [r for r in cand if norm(zh) == norm(r["zh"])] or cand
            if len(cand) > 1 and len(set((x["term"], x["zh"]) for x in cand)) == 1:
                cand = sorted(cand, key=lambda q: q["category"] == "旧版装备")[:1]
            if len(cand) != 1:
                continue
            r = cand[0]
            others = uniq(
                [src, term.get("legacyTarget", "")], [r["term"], r["zh"], *r.get("local", {}).values()]
            )
            if others:
                add_alias(r, others)

                if term["ambiguous"]:
                    r["contextForms"] = uniq(r.get("contextForms", []) + [src])

        elif term["kind"] == "phrase":
            if len(zh) > 45 or zh.startswith(("可能表示", "可能指", "结合语境")):
                continue
            if re.search(r"(?i)(?:^| )purple(?: |$)", src):
                flag = "旧称"

            elif is_russian(src):
                flag = "需语境" if term.get("ambiguous") else ""

            else:
                flag = "需语境" if term.get("ambiguous") or len(src) < 4 else ""

            if norm(src) in game_names and any(norm(zh) == norm(r["zh"]) for r in game_names[norm(src)]):
                continue
            if (norm(src), norm(zh)) in labels:
                continue
            cat = "俄语队聊" if is_russian(src) else "对局短语"
            put(
                "玩家沟通",
                cat,
                src,
                zh,
                en,
                flag=flag,
            )


def add_repository_names(put):
    # CI has no game installation. Use only aliases and canonical spellings
    # already maintained in the repository, without synthesizing Valve labels.
    from term_extensions import ALIASES

    catalog = ljson(BRIDGE / "data/hero-correction.json")
    for hero in catalog["heroes"]:
        name = hero["english"]
        put("Deadlock", "英雄", name, hero["chinese"], aliases=ALIASES.get(name, []), flag="需语境")
    # These are exact vocabulary entries, never candidates for roster correction.
    for name, chinese in catalog.get("localizedOnly", {}).items():
        put("Deadlock", "英雄", name, chinese, aliases=ALIASES.get(name, []), flag="需语境")


def add_tactics(put):
    for number, line in enumerate(ltext(BRIDGE / "Tactics.tsv").splitlines(), 1):
        if not line or line.startswith("#"):
            continue
        if line.count("\t") != 1:
            raise ValueError(f"Invalid Tactics.tsv line {number}")
        left, right = line.split("\t")
        cn = left.split("|")
        eng = right.split("|")
        if not eng[0] or not cn[0]:
            raise ValueError("Missing tactical command or reading")
        put(
            "玩家沟通",
            "战术口令",
            eng[0],
            cn[0],
            aliases=cn[1:] + eng[1:],
            flag="需语境" if min(map(len, eng)) <= 2 else "",
        )


def add_item_abbreviations(game_names, results, put):
    # Keep full in-game expansion and other possible expansions separate.
    gloss = ljson(BRIDGE / "data/build-abbreviations.json")["entries"]
    abbreviations = defaultdict(dict)
    for r in results:
        if r["category"] not in ("装备", "旧版装备", "节庆物品"):
            continue
        for s in r.get("lookup", []):
            if re.fullmatch("[A-Z0-9]{2,7}", s):
                abbreviations[norm(s)][r["term"]] = None
    for e in gloss:
        for en in e["names"]:
            if norm(en) in game_names:
                abbreviations[norm(e["source"])][game_names[norm(en)][0]["term"]] = None

    for use, when in sorted(abbreviations.items()):
        cand = []
        for en in when:
            r = game_names[norm(en)][0]
            cand.append((en, r["zh"], r["category"]))
            if use not in map(norm, r.get("lookup", [])):
                add_alias(r, [use])

        put(
            "英文简写",
            "装备简写",
            use.upper() if len(use) <= 5 and " " not in use else use,
            " / ".join(x[1] for x in cand),
            " / ".join(x[0] for x in cand),
            flag="多义" if len(cand) > 1 else "需语境",
        )


def add_community(put):
    for n, raw in enumerate(ltext(BRIDGE / "CommunityTerms.tsv").splitlines(), 1):
        if not raw or raw.startswith("#"):
            continue
        fields = raw.split("\t")
        if len(fields) < 6 or any(not col or col.strip() != col for col in fields):
            raise ValueError(f"Invalid CommunityTerms.tsv line {n}")
        section, cat, flag, en, name, zh, *also = fields
        put(
            section,
            cat,
            name,
            zh,
            "" if en == "-" else en,
            aliases=also,
            curated=True,
            flag="" if flag == "-" else flag,
        )


def refine_terms(results, tokens):
    # Annotate curated spellings before merging with client labels.
    def extra(r, aliases=None):
        if aliases:
            add_alias(r, aliases)

        r["curated"] = True

    for r in results:
        t = norm(r["term"])
        cat = r["category"]
        if r.get("table"):
            if cat == "地图与目标" and t.endswith(":"):
                r["sourceLabel"] = [r["term"], r["zh"]]
                r["term"] = r["term"].rstrip(": ").strip()
                r["zh"] = r["zh"].rstrip("：: ").strip()
            if re.search(r"(?<=[一-鿿]) (?=[一-鿿])", r["zh"]) and re.fullmatch(r"[一-鿿 ]+", r["zh"]):
                r["sourceLabel"] = [r["term"], r["zh"]]
                r["zh"] = r["zh"].replace(" ", "")
            if "灵翁" in r["zh"]:
                r["sourceLabel"] = [r["term"], r["zh"]]
                r["zh"] = r["zh"].replace("灵翁", "灵瓮")
                extra(
                    r,
                )
        if cat == "战术口令":
            if t in CALLOUTS:
                zh, alias = CALLOUTS[t]
                old = r["zh"]
                r["zh"] = zh
                extra(r, [old, *alias])
        if cat == "玩家叫法" and t == "haze ult":
            r["zh"] = "岚梦大招，子弹之舞"
            extra(r, ["子弹乱舞"])
        if cat == "装备简写" and t == "mb":
            extra(
                r,
            )
        if cat == "设备与输入" and t == "mb":
            extra(
                r,
            )
        if cat == "魂魄与资源" and t == "mb":
            extra(
                r,
            )
        if cat == "魂魄与资源" and t == "golden statue":
            extra(
                r,
            )
        if cat == "魂魄与资源" and t == "sinner's sacrifice":
            extra(
                r,
            )
        if tokens and cat == "地图与目标" and t in ["amber", "sapphire", "breakables"]:
            source = {
                "amber": "citadel_east_team_name",
                "sapphire": "citadel_west_team_name",
                "breakables": "HeroTesting_Breakables",
            }[t]
            if source not in tokens("main") or source not in tokens("main", "schinese"):
                continue

            r["key"] = source
            extra(r, [tokens("main", "schinese")[source]])
        if cat == "对局短语" and t in ["baron", "rosh", "do rosh", "ff15"]:
            r["flag"] = "需语境"
            extra(
                r,
            )
        # Hero aliases come from term_extensions in both full and offline builds.
        if cat == "英雄" and r["term"] in (
            "Abrams", "Baba", "Violet", "Nurse Harrow", "Deadman Danny", "Rat King",
            "Solomon", "Viscous", "Ivy",
        ):
            extra(r)
        if t == "bruh" and cat == "对局短语":
            r["zh"] = "哥们，你认真的？"
            r["flag"] = "需语境"
            extra(
                r,
            )
        if t == "nt" and r["english"] == "nice try":
            extra(r, ["nt team", "nt bro", "nice try bro", "nt man", "nt guys", "nt everyone"])
        if t == "ss" and r["english"] == "screenshot":
            extra(r, ["send ss", "send screenshot", "发截图", "截图发我"])
        if t == "mid" and cat == "地图与目标":
            extra(
                r,
            )
        if t == "ss" and cat == "游戏通用":
            r["english"] = "missing enemy call"

        if t == "kbm" and cat == "设备与输入":
            extra(
                r,
            )
        if t == "id" and cat == "口语缩写":
            r["term"] = "I'd"
            extra(r, ["id"])
        if t == "wassup" and cat == "口语缩写":
            r["term"] = "WSP"
            r["zh"] = "咋了，最近如何"
            r["english"] = "what's up"
            extra(r, ["wassup"])
        if t == "d:" and cat == "直播表情":
            r["zh"] = "震惊，难过"
        if t == "-_-":
            extra(r, ["=_="])
    results[:] = [
        r for r in results if not (r["category"] == "地图与目标" and r["term"] in ("Invalid", "Unassigned"))
    ]
    # Fold plain apostrophe omissions in short chats and keep their typed form searchable.
    for r in results:
        if r["category"] != "对局短语":
            continue
        t = r["term"]
        k = norm(t)
        for start, long in (
            ("dont ", "don't "),
            ("shes ", "she's "),
            ("hes ", "he's "),
            ("im ", "I'm "),
            ("ill ", "I'll "),
            ("theyre ", "they're "),
            ("were going ", "we're going "),
        ):
            if k.startswith(start):
                r["term"] = long + t[len(start) :]
                add_alias(r, [t])
                break
        if k == "mb go mid":
            r["flag"] = "需语境"

    for r in results:
        if r["category"] == "数字与谐音" and r["term"] == "666":
            extra(
                r,
                ["66", "666666", "6666666"],
            )
        if r["category"] == "跨语种队聊" and r["term"] == "www":
            extra(
                r,
                ["wwwww", "wwwwww"],
            )
        if r["category"] == "即时聊天" and r["term"] == "GG":
            extra(r, ["GG了", "这把GG了"])
        if r["category"] == "即时聊天" and r["term"] == "IKR":
            extra(r, ["ikrr"])
        if r["category"] == "语气与情绪" and r["term"] == "LMAO":
            extra(r, ["lmaoo", "lmaooo"])
        if r["category"] == "日常流行语" and r["term"] == "破防":
            extra(r, ["破防了"])
        if r["category"] == "日常流行语" and r["term"] == "我服了":
            extra(r, ["服了"])
        if r["category"] == "设备与输入" and r["term"] == "KBM":
            extra(r, ["MKB"])
        if r["category"] == "身法与操作" and r["term"] == "HMC":
            extra(
                r,
            )


def form(s):
    s = norm(s)
    return (s.rstrip(" !！。，,.?？") or s) if len(s) > 2 and re.search(r"\w", s) else s


def pack(r, q):
    add_alias(r, [q["term"], *q["aliases"]])
    if form(q["zh"]) != form(r["zh"]):
        r["altZh"] = uniq(r.get("altZh", []) + [q["zh"]] + q.get("altZh", []), [r["zh"]])
    if q.get("english") and not r["english"] and norm(q["english"]) != norm(r["term"]):
        r["english"] = q["english"]
    r["curated"] |= q["curated"]
    if q.get("contextForms"):
        r["contextForms"] = uniq(r.get("contextForms", []) + q["contextForms"])
    if q.get("local") and not r.get("local"):
        r["local"] = q["local"]

    if not r["flag"] and q["flag"] not in ("版本限定", "旧称"):
        r["flag"] = q["flag"]


def prioritize(q):
    c = q["category"]
    if c in ("英雄", "英雄技能", "装备", "节庆物品"):
        return 0
    if c in ("战术口令", "短句实译"):
        return 1
    if c in ("旧版装备", "旧版名称"):
        return 5
    if q["curated"]:
        return 2
    if c == "对局短语":
        return 6
    return 4


def prepare_keys(r):
    k = form(r["term"])
    z = form(r["zh"])
    if not k or not z:
        raise ValueError(r)
    if r["category"] == "英雄" and r["term"] == "Pocket":
        r["lookup"] = [x for x in r.get("lookup", []) if norm(x) not in ("mina", "米娜")]
        r["aliases"] = [x for x in r.get("aliases", []) if norm(x) not in ("mina", "米娜")]

    if r["category"] == "英雄":
        if r["term"] == "Mo & Krill":
            add_alias(r, ["mnk", "M&K", "Mo and Krill", "M+K", "莫克"])

    if r["category"] == "对局短语" and k == z and r["english"]:
        r["term"] = r["english"]
        r["english"] = ""
        k = form(r["term"])
    if r["category"] == "装备简写":
        en = r["english"].split(" / ")
        zh = r["zh"].split(" / ")
        check(len(en) == len(zh), "Mismatched item abbreviations")

    return k, z


def find_match(r, k, z, choices, by_exact, kept):
    found = by_exact.get((k, z))
    if r["category"] == "对局短语":
        if k in PHRASE_ALIASES:
            owner = next(
                (
                    q
                    for q in choices[PHRASE_ALIASES[k]]
                    if q["category"]
                    not in (
                        "装备简写",
                        "装备",
                        "英雄技能",
                        "旧版名称",
                        "旧版装备",
                        "英雄",
                        "属性",
                        "战斗统计",
                    )
                    and (k != "rmb" or q["term"] == "M2")
                ),
                None,
            )
            if owner:
                found = owner

    if found and (r.get("hero"), r.get("slot")) != (found.get("hero"), found.get("slot")):
        found = None
    if (
        found
        and r["english"]
        and found["english"]
        and norm(r["english"]) != norm(found["english"])
        and r["category"] != "对局短语"
    ):
        found = None
    if r["category"] == "对局短语":
        if k in PHRASE_SENSES:
            p = next(
                (
                    q
                    for q in choices[PHRASE_SENSES[k]]
                    if q["category"]
                    in (
                        "战术口令",
                        "短句实译",
                        "兵线与战术",
                        "装备与战斗",
                        "对局短语",
                        "身法与操作",
                        "中文游戏黑话",
                    )
                ),
                None,
            )
            if p:
                found = p
    if r["category"] == "短句实译" and k == "my bad":
        found = next((q for q in choices["my bad"] if q["category"] == "战术口令"), None)
    if r["category"] == "中文游戏黑话" and k == "我有大":
        found = next((q for q in choices["my ult is ready"] if q["category"] == "战术口令"), None)
        add_alias(found, [r["english"]])
        r["english"] = ""
    if (
        not found
        and k
        in (
            "on my way",
            "well played",
            "good job",
            "good game",
            "thanks",
            "thank you",
            "nice try",
            "no problem",
            "retreat",
            "fall back",
            "i need help",
            "sorry",
            "group up",
            "get back",
            "help",
            "good luck",
            "wait for me",
            "wait for my ult",
            "nice shot",
            "go back",
            "push mid",
            "dont fight",
            "don't fight",
            "need help",
            "good game well played",
            "all good",
            "well done",
            "be careful",
            "good luck have fun",
            "cover me",
            "nice one",
            "no worries",
            "stop chasing",
            "get out",
            "go go go",
            "defend base",
            "defend",
            "heal me",
            "back off",
            "hold on",
            "i have ult",
            "no ult",
            "gl hf",
            "gg wp",
            "enemy missing",
            "go next",
            "go again",
            "run the urn",
            "push",
            "on my way to you",
        )
        and choices.get(k)
    ):
        found = choices[k][0]
    if (
        not found
        and r["category"] == "对局短语"
        and k
        in (
            "g2g",
            "gg",
            "g g",
            "e z",
            "wp",
            "afk",
            "gtg",
            "cc",
            "ns",
            "cd",
            "n1",
            "kb",
            "lol",
            "ty",
            "pls",
            "plz",
            "tysm",
            "ez",
            "ffs",
        )
    ):
        if k in PREFERRED_SENSES:
            found = next(
                (
                    rr
                    for rr in kept
                    if rr["section"] == "英文简写" and norm(rr["english"]) == PREFERRED_SENSES[k]
                ),
                None,
            )
    if not found and r["category"] == "对局短语":
        sel = [
            e
            for e in choices[k]
            if e["category"]
            not in ("装备简写", "英雄技能", "装备", "英雄", "旧版装备", "旧版名称", "段位", "节庆物品")
        ]
        same = [e for e in sel if len(z) >= 2 and z in form(e["zh"])]
        if same:
            found = same[0]
        elif (
            len(sel) == 1
            and sel[0]["curated"]
            and k
            not in (
                "re",
                "ns",
                "dc",
                "ms",
                "wp",
                "ult",
                "tf",
                "hm",
                "lm",
                "ap",
                "ss",
                "b",
                "go",
                "mom",
                "ult ready",
                "blue",
                "purple",
                "green",
                "be careful",
                "help",
                "on me",
                "miss",
                "hook",
                "push",
                "def",
                "gg",
                "freeze",
                "mid",
                "back",
                "sell",
                "deny",
                "pick",
                "charge",
                "bot",
                "up",
                "top",
                "shot",
                "carry",
                "hit",
                "down",
                "farm",
                "afk",
                "9",
                "support",
                "roam",
                "rat",
                "silence",
                "curse",
                "lg",
                "tf",
                "boost",
                "sac",
                "mad",
                "save",
                "slow",
                "block",
                "tp",
            )
            and sel[0]["section"] != "中文网络"
        ):
            found = sel[0]
        if not found and len(sel) > 1:
            found = next((c for c in sel if norm(c["english"]) == ABBREVIATION_MEANINGS.get(k)), None)
    return found


def merge_rows(results):
    """Join only compatible meanings. Distinct readings share lookup keys."""
    choices = defaultdict(list)
    by_exact = {}
    kept = []
    for r in sorted(results, key=prioritize):
        k, z = prepare_keys(r)
        found = find_match(r, k, z, choices, by_exact, kept)
        if found:
            pack(found, r)
            continue
        kept.append(r)
        by_exact[k, z] = r
        choices[k].append(r)
    return finalize(kept, choices)


def finalize(kept, choices):
    # Audit alt translations where a formal label and a community nickname might collide.
    for r in kept:
        if r.get("local"):
            r["aliases"] = [u for u in r["aliases"] if norm(u) not in set(map(norm, r["local"].values()))]

        if "altZh" in r:
            seen = {form(r["zh"])}
            variants = []
            for w in r["altZh"]:
                if form(w) not in seen:
                    seen.add(form(w))
                    variants.append(w)
            r["altZh"] = variants
        if r.get("altZh"):
            r["aliases"] = uniq(r["aliases"], r["altZh"])
        if r["category"] == "对局短语" and r["term"] in ("g g", "e z"):
            r["flag"] = "需语境"
        if r["category"] == "英雄技能" and r.get("hero") == "Pocket" and r["slot"] == 3:
            add_alias(r, ["口袋箱子", "进箱", "Pocket case", "Pocket suitcase"])
        r["id"] = (
            "DL-"
            + hashlib.sha256(
                "|".join([r["category"], norm(r["term"]), r["zh"], r["english"], r.get("key", "")]).encode(
                    "utf-8"
                )
            ).hexdigest()[:12]
        )

        if not r["flag"] and len(choices[form(r["term"])]) > 1:
            r["flag"] = "多义"
        if r["category"] == "英雄技能" and r["slot"] == 4:
            check(r.get("hero"), "Ultimate has no hero")
        if r["term"] == "CST":
            r["flag"] = "多义"

        if r["term"] == "NT" and r["section"] == "中文网络":
            r["flag"] = "攻击性"
        if r["section"] == "中文网络" and r["term"] == "CN":
            r["flag"] = "多义"
        if r.get("contextForms") and not r["flag"]:
            r["flag"] = "需语境"

    return kept


def check(ok, msg):
    if not ok:
        raise ValueError(msg)


def key(s):
    return " ".join(unicodedata.normalize("NFKC", s).replace("’", "'").replace("‘", "'").lower().split())


def encode(rows):
    check(len({r["id"] for r in rows}) == len(rows) > 0, "Duplicate chat term identifiers or empty input")
    primary = {}
    index = defaultdict(set)
    lines = []
    for r in rows:
        term, zh, en = r["term"], r["zh"], r["english"]
        header = [
            r["id"],
            r["section"],
            r["category"],
            r["flag"],
            term,
            zh,
            en,
            r.get("hero", ""),
            str(r.get("slot", "")),
        ]
        variants = [term, *r["aliases"], *r.get("altZh", []), *r.get("local", {}).values()]
        # Only real spellings. Never add search tags, prose, source links, flags or full examples.
        if len(zh) <= 22 and not re.search(
            r"[、，。/…；：]|可能|泛指|特指|表示|语境|也可|用来|也指|通常|或者", zh
        ):
            variants.append(zh)
        if (
            en
            and len(en) <= 48
            and not re.search("[/:;()]", en)
            and r["category"] not in ("装备简写", "玩家叫法")
        ):
            variants.append(en)
        forms = set()
        for v in variants:
            k = key(v)
            if k and len(k) <= 75 and not re.search(r"https?://|\bDLTERM[0-9]+X\b", k, re.I):
                forms.add(k)
                index[k].add(r["id"])
        check(key(term) in forms, "lost headword " + r["id"])
        primary[r["id"]] = key(term)
        row = header + sorted(forms)
        check(not any(re.search(r"[\x00-\x1f\x7f\u2028\u2029]", s) for s in row), "unescaped control")
        lines.append("\t".join(row))
    blob = ("\n".join(lines) + "\n").encode("utf-8")
    no = sorted(k for k, v in primary.items() if k not in index[v])
    check(not no, "missing primary keys")
    check(len(blob) <= 4_800_000, "Chat index too large")
    return blob, len(index)


def emit(game):
    # Keep offline fixtures separate. A test run must not downgrade an existing game build.
    dest = OUTPUT / ("MessageTerms.tsv" if game else "MessageTerms.community.tsv")
    rows = build_rows(game)
    blob, keys = encode(rows)
    dest.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=dest.parent, delete=False) as stream:
        temp = Path(stream.name)
        try:
            stream.write(blob)
            stream.close()
            temp.replace(dest)
        finally:
            temp.unlink(missing_ok=True)
    origin = "community+client" if game else "community"
    provenance_name = "MessageTerms.provenance.json" if game else "MessageTerms.community.provenance.json"
    provenance_sources = {
        "scripts/term_extensions.py": hashlib.sha256(
            (ROOT / "scripts" / "term_extensions.py").read_bytes()
        ).hexdigest(),
        "src/Bridge/data/hero-correction.json": hashlib.sha256(
            (BRIDGE / "data" / "hero-correction.json").read_bytes()
        ).hexdigest(),
    }
    terms_path = BRIDGE / "data" / "terms.json"
    if terms_path.is_file():
        provenance_sources["src/Bridge/data/terms.json"] = hashlib.sha256(terms_path.read_bytes()).hexdigest()
    provenance = {
        "schema": "chat-terms-provenance-v1",
        "output": dest.name,
        "outputSha256": hashlib.sha256(blob).hexdigest(),
        "outputBytes": len(blob),
        "mode": origin,
        "rows": len(rows),
        "keys": keys,
        "sources": provenance_sources,
    }
    (OUTPUT / provenance_name).write_text(
        json.dumps(provenance, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
    )
    print(f"CHAT_TERMS={len(rows)} keys={keys} source={origin} sha256={provenance['outputSha256']}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    options = parser.add_mutually_exclusive_group()
    options.add_argument("--game", type=Path, help="Installed Deadlock folder, or DEADLOCK_TRANSLATE_GAME")
    options.add_argument(
        "--community-only", action="store_true", help="Offline fixtures using only the authored source"
    )
    args = parser.parse_args()
    path = args.game or os.environ.get("DEADLOCK_TRANSLATE_GAME")
    if not path and not args.community_only:
        parser.error("Specify the game folder or pass --community-only")
    game = None if args.community_only else Path(path) / "game/citadel"
    emit(game)


if __name__ == "__main__":
    main()
