# Modify only GameInfo/FileSystem/SearchPaths. Preserve the rest of the user's config.
function Dlt-DecodeToken([string]$value){
    if(-not $value.StartsWith('"')){return $value}
    [regex]::Replace($value.Substring(1,$value.Length-2),'\\([\\"])',{param($m)$m.Groups[1].Value})
}
function Get-DltSearchPathsPlan([byte[]]$Bytes,[switch]$EnsureAddons,[switch]$EntriesOnly){
    $bom=$Bytes.Length -ge 3 -and $Bytes[0] -eq 239 -and $Bytes[1] -eq 187 -and $Bytes[2] -eq 191
    $offset=if($bom){3}else{0}
    $text=[Text.UTF8Encoding]::new($false,$true).GetString($Bytes,$offset,$Bytes.Length-$offset)
    $tokens=@([regex]::Matches($text,'//[^\r\n]*|/\*[\s\S]*?\*/|"(?:\\.|[^"\\])*"|[{}]|[^\s{}"]+')|Where-Object {-not $_.Value.StartsWith('//') -and -not $_.Value.StartsWith('/*')})
    $frames=[Collections.Generic.List[object]]::new();$found=[Collections.Generic.List[object]]::new()
    for($i=0;$i -lt $tokens.Count;){
        $key=$tokens[$i]
        if($key.Value -match '^\[.*\]$'){$i++;continue}
        if($key.Value -eq '}'){
            if(-not $frames.Count){throw 'Unbalanced gameinfo; verify game files in Steam first.'}
            $frame=$frames[$frames.Count-1];$frames.RemoveAt($frames.Count-1)
            if($frame.path -eq 'gameinfo/filesystem/searchpaths'){$found.Add($frame)}
            $i++;continue
        }
        if($key.Value -eq '{' -or $i+1 -ge $tokens.Count){throw 'Invalid gameinfo key/value layout.'}
        $value=$tokens[$i+1];$i+=2;$name=(Dlt-DecodeToken $key.Value).ToLowerInvariant()
        if($value.Value -eq '{'){
            $prefix=if($frames.Count){$frames[$frames.Count-1].path+'/'}else{''}
            $frames.Add([pscustomobject]@{path=$prefix+$name;insert=$value.Index+1;entries=[Collections.Generic.List[object]]::new()});continue
        }
        if($value.Value -eq '}' -or -not $frames.Count){throw 'Invalid gameinfo value.'}
        $frames[$frames.Count-1].entries.Add([pscustomobject]@{key=$name;index=$key.Index;conditional=($i -lt $tokens.Count -and $tokens[$i].Value -match '^\[.*\]$');value=(Dlt-DecodeToken $value.Value).Replace('\','/').TrimEnd('/').ToLowerInvariant()})
    }
    if($frames.Count -or $found.Count -ne 1){throw 'No unique GameInfo/FileSystem/SearchPaths block; no changes made.'}
    $block=$found[0]
    foreach($base in @('citadel','core')){if(-not @($block.entries|Where-Object {$_.key -eq 'game' -and $_.value -eq $base}).Count){throw ('Missing base Game '+$base+' search path; verify game files in Steam first.')}}
    if($EntriesOnly){return $block.entries.ToArray()}
    $required=@(@('Mod','citadel'),@('Write','citadel'),@('Mod','core'),@('Write','core'))
    if($EnsureAddons){$required+=,@('Game','citadel/addons')}
    $added=[Collections.Generic.List[string]]::new()
    foreach($pair in $required){if(-not @($block.entries|Where-Object {$_.key -eq $pair[0].ToLowerInvariant() -and $_.value -eq $pair[1]}).Count){$added.Add($pair[0]+' '+$pair[1])}}
    if(-not $added.Count){return [pscustomobject]@{Changed=$false;Bytes=$Bytes;Added=@();AddedAddon=$false}}
    $newline=if($text.Contains("`r`n")){"`r`n"}else{"`n"}
    $insert=$newline+(($added|ForEach-Object {'            '+$_}) -join $newline)+$newline
    $updated=$text.Substring(0,$block.insert)+$insert+$text.Substring($block.insert)
    [byte[]]$encoded=[Text.UTF8Encoding]::new($false).GetBytes($updated)
    if($bom){$encoded=[byte[]](@(239,187,191)+$encoded)}
    [pscustomobject]@{Changed=$true;Bytes=$encoded;Added=@($added.ToArray());AddedAddon=$added.Contains('Game citadel/addons')}
}
function Update-DltGameinfoOwnership($Manifest,[byte[]]$Before,[string]$BeforeHash,[string]$AfterHash,[bool]$AddedAddon){
    $owned=$Manifest.gameinfoChanged -and $Manifest.gameinfoAfterHash -ieq $BeforeHash
    if($AddedAddon -and -not $owned){$Manifest|Add-Member -NotePropertyName gameinfoBefore -NotePropertyValue ([Convert]::ToBase64String($Before)) -Force;$owned=$true}
    # External modifications invalidate the older full-file restore snapshot.
    $Manifest|Add-Member -NotePropertyName gameinfoChanged -NotePropertyValue ([bool]$owned) -Force
    $Manifest|Add-Member -NotePropertyName gameinfoAfterHash -NotePropertyValue $AfterHash -Force
}
# Only reorder complete, unconditional Game lines from the active SearchPaths block.
# Ignore commented paths and never move unrelated entries in another section.
function Get-DltChatLines([string]$Text,[object[]]$Entries){
    $lines=[regex]::Split($Text,"(?<=`n)")
    $indices=@{}
    $offset=0
    for($i=0;$i -lt $lines.Length;$i++){
        $line=$lines[$i]
        if($line -match '^(?<indent>[\t ]*)"?Game"?[\t ]+"?citadel[/\\](addons|yisuobang)[/\\]?"?[\t ]*(?://[^\r\n]*)?\r?\n?$'){
            $indices[[int]($offset+$Matches.indent.Length)]=$i
        }
        $offset+=$line.Length
    }
    $result=@{lines=$lines;ysb=-1;addons=-1;ambiguous=$false}
    foreach($name in @('yisuobang','addons')){
        $entriesForPath=@($Entries|Where-Object {$_.key -eq 'game' -and $_.value -eq ('citadel/'+$name)})
        if(-not $entriesForPath.Count){continue}
        if($entriesForPath.Count -ne 1 -or $entriesForPath[0].conditional -or -not $indices.ContainsKey($entriesForPath[0].index)){
            $result.ambiguous=$true;continue
        }
        $slot=if($name -eq 'addons'){'addons'}else{'ysb'}
        $result[$slot]=$indices[$entriesForPath[0].index]
    }
    return $result
}
function Get-DltYsbChatState([string]$GamePath){
    $citadel=Join-Path ([IO.Path]::GetFullPath($GamePath)) 'game\citadel'
    $gi=Join-Path $citadel 'gameinfo.gi';$vpk=Join-Path $citadel 'yisuobang\pak01_dir.vpk'
    $state=[ordered]@{detected=$false;enabled=$false;package=$false;pathIndex=-1;addonsIndex=-1;status='absent';path=$null;packagePath=$null}
    if(-not(Test-Path -LiteralPath $gi -PathType Leaf)){return [pscustomobject]$state}
    try{
        NoLinks $gi
        $bytes=[IO.File]::ReadAllBytes($gi)
        $text=[Text.UTF8Encoding]::new($false,$true).GetString($bytes).TrimStart([char]0xfeff)
        $block=Get-DltChatLines $text @(Get-DltSearchPathsPlan $bytes -EntriesOnly)
        $state.pathIndex=$block.ysb;$state.addonsIndex=$block.addons
        if($state.pathIndex -ge 0){$state.path=$block.lines[$state.pathIndex].Trim()}
        $state.packagePath=$vpk
        $state.package=[bool](Test-Path -LiteralPath $vpk -PathType Leaf)
        $state.enabled=($state.pathIndex -ge 0 -and $state.package -and -not $block.ambiguous)
        $state.detected=$state.pathIndex -ge 0 -or $state.package
        $state.status=if(-not $state.detected){'absent'}elseif($block.ambiguous){'ambiguous'}elseif(-not $state.package){'path-without-package'}elseif($state.pathIndex -lt 0){'package-without-path'}elseif($state.addonsIndex -lt 0){'package-without-addons-path'}elseif($state.pathIndex -lt $state.addonsIndex){'ysb-first'}else{'addons-first'}
    }catch{$state.status='unknown'}
    [pscustomobject]$state
}
function Get-DltInstallPathsPlan([byte[]]$Bytes,[string]$GamePath,[ValidateSet('preserve','tongpin','ysb')][string]$ChatPriority='preserve'){
    $plan=Get-DltSearchPathsPlan $Bytes -EnsureAddons
    $plan|Add-Member -NotePropertyName ChatOrderChanged -NotePropertyValue $false
    if($ChatPriority -eq 'preserve' -or -not(Test-Path -LiteralPath (Join-Path $GamePath 'game\citadel\yisuobang\pak01_dir.vpk') -PathType Leaf)){return $plan}
    $utf8=[Text.UTF8Encoding]::new($false,$true)
    $raw=$utf8.GetString($plan.Bytes)
    $text=$raw.TrimStart([char]0xfeff)
    $block=Get-DltChatLines $text @(Get-DltSearchPathsPlan $plan.Bytes -EntriesOnly)
    if($block.ambiguous -or $block.ysb -lt 0 -or $block.addons -lt 0){return $plan}
    $preferTongpin=$ChatPriority -eq 'tongpin'
    if($preferTongpin -eq ($block.ysb -gt $block.addons)){return $plan}
    $lines=[Collections.Generic.List[string]]::new()
    $lines.AddRange([string[]]$block.lines)
    $line=$lines[$block.ysb];$lines.RemoveAt($block.ysb)
    # The former addons index is the insertion position in both directions.
    $lines.Insert($block.addons,$line)
    $updated=$raw.Substring(0,$raw.Length-$text.Length)+($lines -join '')
    $plan.Bytes=$utf8.GetBytes($updated)
    $plan.Changed=$true;$plan.ChatOrderChanged=$true
    return $plan
}
