function valid(panel) { try { return !!panel && (!panel.IsValid || panel.IsValid()); } catch (_) { return false; } }
function rootOf(panel) {
    for (var depth = 0; depth < 32 && valid(panel); depth++) {
        var parent = null; try { parent = panel.GetParent ? panel.GetParent() : null; } catch (_) { return null; }
        if (!parent) return panel; panel = parent;
    }
    return null;
}
function find(panel, id) { try { return valid(panel) ? panel.FindChildTraverse(id) : null; } catch (_) { return null; } }
function classes(panel, name) { try { return panel.FindChildrenWithClassTraverse(name) || []; } catch (_) { return []; } }
function text(panel) { try { return valid(panel) ? String(panel.text || '') : ''; } catch (_) { return ''; } }
function count(panel) { try { return valid(panel) ? panel.GetChildCount() : 0; } catch (_) { return 0; } }
function child(panel, i) { try { return panel.GetChild(i); } catch (_) { return null; } }
function has(panel, name) { try { return valid(panel) && panel.BHasClass(name); } catch (_) { return false; } }
function inside(panel, ancestor) {
    for (var depth = 0; depth < 32 && valid(panel); depth++) {
        if (panel === ancestor) return true;
        try { panel = panel.GetParent ? panel.GetParent() : null; } catch (_) { return false; }
    }
    return false;
}
function normalized(value) { return String(value || '').replace(/\s+/g, ' ').trim(); }
function contentText(panel) {
    var stack = [panel], result = [], visited = 0;
    while (stack.length && visited++ < 32) {
        var item = stack.pop();
        if (!valid(item) || has(item, 'DltTranslationBox') || has(item, 'DltTranslation') || has(item, 'DltBubbleTranslation')) continue;
        var value = text(item);
        if (value) { result.push(value); continue; }
        for (var i = Math.min(count(item), 16) - 1; i >= 0; i--) stack.push(child(item, i));
    }
    return normalized(result.join(' '));
}
var localChannelNames = null;
function channelOf(value) {
    value = normalized(value).toLowerCase();
    if (!value) return '';
    // The native placeholder and history prefix are localized separately.
    // Never infer a channel from a substring of another label or player name.
    if (!localChannelNames) {
        localChannelNames = {};
        if (typeof $.Localize === 'function') {
            var labels = [['#citadel_chat_allies','team'],['#citadel_chat_placeholder_team','team'],
                ['#citadel_chat_all','all'],['#citadel_chat_placeholder','all'],['#citadel_chat_placeholder_party','party']];
            for (var i = 0; i < labels.length; i++) {
                try {
                    var key = labels[i][0], name = normalized($.Localize(key)).toLowerCase();
                    if (!name || name.charAt(0) === '#' || name === key.slice(1)) continue;
                    var prior = localChannelNames['@' + name];
                    localChannelNames['@' + name] = prior && prior !== labels[i][1] ? 'conflict' : labels[i][1];
                } catch (_) {}
            }
        }
    }
    var localized = localChannelNames['@' + value];
    if (localized) return localized === 'conflict' ? '' : localized;
    value = value.replace(/^(?:对|對|发给|發給|to\b)\s*/, '').replace(/\s*[:：]$/, '');
    if (/^(?:\[.*\]|【.*】|（.*）|\(.*\))$/.test(value)) value = value.slice(1,-1).trim();
    if (/^(?:party|队伍|隊伍|小队|小隊|组队|組隊|группа)$/.test(value)) return 'party';
    if (/^(?:allies|ally|team|友方|队友|隊友|友军|友軍|盟友|команда|союзник|союзникам)$/.test(value)) return 'team';
    if (/^(?:all|全部|所有人|全体|全體|всем)$/.test(value)) return 'all';
    return '';
}
function stockSubmit() {
    return find(context, 'ChatLinesPanel') && !find(context, 'ChatMessages') ? 'CitadelChatTextSubmitted' : 'CitadelChatInputSubmitted';
}
