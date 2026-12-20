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
        if (!valid(item) || has(item, 'DltTranslation') || has(item, 'DltBubbleTranslation')) continue;
        var value = text(item);
        if (value) { result.push(value); continue; }
        for (var i = Math.min(count(item), 16) - 1; i >= 0; i--) stack.push(child(item, i));
    }
    return normalized(result.join(' '));
}
function channelOf(value) {
    value = normalized(value).toLowerCase();
    if (/\bparty\b|队伍|隊伍|小队|小隊|组队|組隊|группа/.test(value)) return 'party';
    if (/allies|\bally\b|\bteam\b|友军|友軍|盟友|команда|союзник/.test(value)) return 'team';
    if (/\ball\b|全部|所有人|全体/.test(value)) return 'all';
    return '';
}
function stockSubmit() {
    return find(context, 'ChatLinesPanel') && !find(context, 'ChatMessages') ? 'CitadelChatTextSubmitted' : 'CitadelChatInputSubmitted';
}
