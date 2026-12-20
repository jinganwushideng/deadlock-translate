"""Construct and decode the local test VPK using the verified baseline resources."""
import json,os,re,shutil,struct,subprocess,sys,zlib
from pathlib import Path
if not __debug__:
    raise RuntimeError("VPK assertions require ordinary Python without -O")
R=Path.cwd()
E=sys.argv[1]
L=E=='Lite'
B=Path(sys.argv[2])
V=Path(os.environ['DLT_RESOURCE_VIEWER'])
area=R/'artifacts/gate-vpk'
area.mkdir()
opts=['--lite'] if L else []
from release_gate import read,digest as sha
def run(name,*args):
    print(name,flush=True)
    subprocess.run(list(map(str,args)),check=True)
sys.path.insert(0,str(B))
import repack as pk,build
info=read(R/'build-info.json')
old=read(B/E/'srcroot/build-info.json')
product=build.product_name(E)+'-'+old['version']
prior=B/E/'release'/product
assert read(prior/'build-info.json')==old
manifest=read(prior/'package-manifest.json')
assert all(sha(prior/f['file'])==f['sha256'].lower() for f in manifest['files'])
key=(R/'artifacts/pairing.key').read_bytes().strip()
oldkey=(prior/'pairing.key').read_bytes().strip()
assert len(key)>=32 and len(oldkey)>=32
run('check',sys.executable,'scripts/build_identity.py','--check',*opts)
run('prep',sys.executable,'-c','import sys;sys.path.insert(0,"scripts");import prepare_mod;prepare_mod.prepare('+str(L)+')')
stage=R/'artifacts'/('addon-lite' if L else 'addon')/'content/citadel/panorama'
# Only these resources are regenerated in the incremental build. Refuse
# to package old compiled data if other authored Panorama inputs changed.
def static_inputs(root):
    ignored={'panorama/layout/chat.xml','panorama/layout/citadel_hud_top_bar_chat.xml',
             'panorama/scripts/dlt_chat.js','panorama/scripts/dlt_settings_window.js','panorama/scripts/dlt_build_transport.js',
             'panorama/styles/dlt_chat.css'}
    return {f.relative_to(root).as_posix():f.read_text('utf-8-sig') for f in root.rglob('*')
            if f.is_file() and f.relative_to(root).as_posix() not in ignored}
if static_inputs(R/'mod') != static_inputs(B/E/'srcroot/mod'):
    raise RuntimeError('Panorama inputs changed outside the incremental build. Recompile the baseline.')
css=(stage/'styles/dlt_chat.css').read_text('utf8')
basecss=(B/E/'srcroot/mod/panorama/styles/dlt_chat.css').read_text('utf8').strip()
assert css.startswith(basecss)
rules={}
for sel,body in re.findall(r'([^{}]+)\{([^{}]+)\}',re.sub(r'/\*.*?\*/','',css[len(basecss):],flags=re.S)):
    props={}
    for k,v in re.findall(r'([\w-]+):\s*([^;]+);',body):
        props[re.sub(r'-([a-z])',lambda m:m[1].upper(),k)]=v.strip()
    for name in sel.split(','):rules[name.strip()]=props
assert len(rules)>=16
def inline(js):
    def edit(a,b):
        nonlocal js
        assert js.count(a)==1,a
        js=js.replace(a,b)
    style=r'''
    // Generated from the hint stylesheet for the existing Panorama template.
    var hintStyles = RULES, hintLines = null, hintPreviousHeight = '';
    function hintStyle(panel, rule) {
        var values = hintStyles[rule];
        for (var key in values) {
            if (Object.prototype.hasOwnProperty.call(values, key)) {
                try { panel.style[key] = values[key]; } catch (_) {}
            }
        }
    }
    function reserveHintRows(count) {
        if (!count) {
            if (valid(hintLines)) hintLines.style.height = hintPreviousHeight;
            hintLines = null;
            return;
        }
        var lines = find(context, 'ChatLinesArea');
        if (!valid(lines)) return;
        if (hintLines !== lines) {
            hintPreviousHeight = lines.style.height || '';
            hintLines = lines;
        }
        hintStyle(lines, count > 3 ? 'CitadelChat.DltHintsTwo #ChatLinesArea' : 'CitadelChat.DltHintsOne #ChatLinesArea');
    }
'''.replace('RULES',json.dumps(rules,separators=(',',':')))
    edit('    function hideDraftHints() {',style+'    function hideDraftHints() {')
    edit("context.SetHasClass('DltHintsOne', false);","reserveHintRows(0);\n            context.SetHasClass('DltHintsOne', false);")
    edit("context.SetHasClass('DltHintsOne', count <= 3);","reserveHintRows(count);\n        context.SetHasClass('DltHintsOne', count <= 3);")
    edit("panel.AddClass(className);\n        return panel;\n    }\n    function ensureDraftHost",'''panel.AddClass(className);
        if (className === 'DltHintZh' || className === 'DltHintEn') hintStyle(panel, '.DltHintCopy Label');
        hintStyle(panel, '.' + className);
        return panel;
    }
    function ensureDraftHost''')
    edit('            slot.card.visible = true;\n            slot.signature = signature;',"""            hintStyle(slot.card, '.DltHintCard');
            hintStyle(slot.icon, '.DltHintIcon');
            hintStyle(slot.en, '.DltHintEn');
            if (item.kind === 'hero') {
                hintStyle(slot.card, '.DltHintCard.DltHintHero');
                hintStyle(slot.icon, '.DltHintHero .DltHintIcon');
                hintStyle(slot.en, '.DltHintHero .DltHintEn');
            } else if (item.kind === 'ability') hintStyle(slot.card, '.DltHintCard.DltHintAbility');
            else if (item.kind === 'item') hintStyle(slot.card, '.DltHintCard.DltHintItem');
            if (mode !== 'bilingual') hintStyle(slot.en, '.DltHintSingleLanguage .DltHintEn');
            slot.card.visible = true;
            slot.signature = signature;""")
    return js
prev=pk.unpack(prior/'dlt_translate_dir.vpk',area/'before')
dst=area/'pack'
shutil.copytree(prev,dst)
files={}
for stem in ['dlt_chat','dlt_settings_window'] + ([] if L else ['dlt_build_transport']):
    path='panorama/scripts/'+stem+'.vjs_c'
    code=(stage/'scripts'/(stem+'.js')).read_text('utf8')
    if stem=='dlt_chat':
        code=inline(code)
        assert info['buildId'] in code and ('var LITE = '+str(L).lower()+';') in code
        assert '__DLT_' not in code
    data=code.replace('\n','\r\n').encode()
    resource=(prev/path).read_bytes()
    entry,start,n=pk.layout(resource)[b'DATA']
    prevdata=resource[start:]
    assert data.count(key)==prevdata.count(oldkey) and b'__PAIRING__' not in data
    if stem=='dlt_chat':assert data.count(key)==2
    prefix=bytearray(resource[:start])
    oldcrc=struct.pack('<I',zlib.crc32(prevdata))
    assert prefix.count(oldcrc)==1
    prefix=prefix.replace(oldcrc,struct.pack('<I',zlib.crc32(data)))
    struct.pack_into('<I',prefix,0,start+len(data))
    struct.pack_into('<I',prefix,entry+8,len(data))
    assert pk.layout(prefix+data)[b'DATA']==(entry,start,len(data))
    (dst/path).write_bytes(prefix+data)
    files[path]=data
out=area/'dlt_translate_dir.vpk'
pk.run(pk.VPK_EDIT,dst,'-o',out,'--single-file','--no-progress')
after=pk.unpack(out,area/'after')
before,now=pk.file_hashes(prev),pk.file_hashes(after)
changed={k for k in now if now[k]!=before[k]}
assert before.keys()==now.keys() and pk.SCRIPT in changed and changed.issubset(files),changed
fixture=area/'gameinfo.gi'
shutil.copyfile(B/E/'vpk/gameinfo.gi',fixture)
for name,data in files.items():
    dest=area/(Path(name).stem+'.js')
    run('decode-'+dest.stem,V,'-i',out,'-d','-f',name,'-o',dest,'--game',fixture)
    assert dest.read_bytes()==data
    run('syntax-'+dest.stem,'node','--check',dest)
proof=dict(buildId=info['buildId'],base=old['buildId'],sha256=sha(out),resources=len(now),changed=sorted(changed),styleSelectors=len(rules),decoded=True,checksums=True,paired=True)
print(proof,flush=True)
(area/'proof.json').write_text(json.dumps(proof,indent=2))



