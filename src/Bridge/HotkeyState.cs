namespace DeadlockTranslate;

public enum HotkeyAction { Pass, Trigger, Test, Suppress }
public readonly record struct HotkeyContext(bool Enabled,bool ChatOpen,bool Fresh,bool GameForeground,bool TestAllowed,bool TestActive,bool Composing=false);
public readonly record struct HotkeyDecision(HotkeyAction Action,LogReason Reason=LogReason.None,bool Codex=false);
public sealed class HotkeyState {
    private bool enterPassed;
    public KeyModifiers Held {get;private set;}
    public int SwallowedKey {get;private set;}
    public void Seed(KeyModifiers modifiers){Held=modifiers;}
    public void RecoverEnter(bool physicallyDown){if(!physicallyDown)enterPassed=false;}
    public void RecoverRelease(bool physicallyDown){if(!physicallyDown)SwallowedKey=0;}
    public HotkeyDecision Process(HotkeyChord chord,int key,int scan,int flags,bool down,bool up,HotkeyContext context){
        var modifier=HotkeyChord.Modifier(key,scan,flags);
        if(modifier!=0){if(down)Held|=modifier;else if(up)Held&=~modifier;return new(HotkeyAction.Pass);}
        if(chord.Canonical=="NumEnter" && key==13 && (flags&1)==0)return new(HotkeyAction.Pass);
        if(key==SwallowedKey){if(up)SwallowedKey=0;return new(HotkeyAction.Suppress);}
        // Preserve the complete native keypress even if chat opens or Shift is released during repeat.
        var codex=key==13 && chord.Canonical=="Enter" && Held is KeyModifiers.LeftControl or KeyModifiers.RightControl;
        if(key==13 && chord.Canonical=="Enter"){
            if(up){enterPassed=false;return new(HotkeyAction.Pass);}
            if(!down)return new(HotkeyAction.Pass);
            if(enterPassed)return new(HotkeyAction.Pass);
            if(context.Composing || (Held!=0 && !codex) || (flags&0x10)!=0 ||
               (!(context.TestActive&&context.TestAllowed) &&
                (!context.ChatOpen||!context.Enabled||!context.GameForeground||!context.Fresh))){
                enterPassed=true;
                return new(HotkeyAction.Pass);
            }
        }
        if(!down||key!=chord.VirtualKey)return new(HotkeyAction.Pass);
        if(!codex && !chord.Matches(Held))return new(HotkeyAction.Pass,LogReason.ModifiersMismatch);
        if((flags&0x10)!=0)return new(HotkeyAction.Pass,LogReason.Injected);
        if(context.TestActive&&context.TestAllowed){SwallowedKey=key;return new(HotkeyAction.Test);}
        if(!context.GameForeground)return new(HotkeyAction.Pass,LogReason.ForegroundOther);
        if(!context.Enabled)return new(HotkeyAction.Pass,LogReason.Disabled);
        if(!context.Fresh)return new(HotkeyAction.Pass,LogReason.StaleBridge);
        if(!context.ChatOpen)return new(HotkeyAction.Pass,LogReason.NoChat);
        SwallowedKey=key;return new(HotkeyAction.Trigger,Codex:codex);
    }
}
