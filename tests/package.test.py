import hashlib,json,pathlib,struct,sys,re
root=pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0,str(root/'scripts'))
from vpk import Vpk
info=json.loads((root/'build-info.json').read_text(encoding='utf-8-sig'))
lite=info.get('edition')=='lite'
version=json.loads((root/'version.json').read_text(encoding='utf-8'))['liteVersion' if lite else 'version']
package=root/'dist'/(('DeadlockTranslate-Lite-' if lite else 'DeadlockTranslate-')+version)
exe=(package/'DeadlockTranslate.exe').read_bytes()
pe=struct.unpack_from('<I',exe,0x3c)[0]
assert exe[pe:pe+4]==b'PE\0\0'
assert struct.unpack_from('<H',exe,pe+24+68)[0]==2,'must be a Windows GUI-subsystem process'
vpk=Vpk(package/'dlt_translate_dir.vpk')
expected={'panorama/scripts/dlt_native_bubble.vjs_c','panorama/layout/citadel_hud_top_bar_chat.vxml_c','panorama/styles/dlt_native_bubble.vcss_c','panorama/layout/chat.vxml_c','panorama/scripts/dlt_chat.vjs_c','panorama/styles/dlt_chat.vcss_c','panorama/layout/dlt_menu.vxml_c','panorama/scripts/dlt_menu.vjs_c','panorama/styles/dlt_menu.vcss_c','panorama/layout/dlt_settings_window.vxml_c','panorama/scripts/dlt_settings_window.vjs_c','panorama/styles/dlt_settings_window.vcss_c'}
expected.update({'panorama/layout/dlt_toast.vxml_c','panorama/layout/dlt_voice_captions.vxml_c','panorama/styles/dlt_toast.vcss_c'})
if not lite:
    expected.update({
        'panorama/layout/citadel_shop_mods_build.vxml_c','panorama/layout/citadel_shop_mods_build_category.vxml_c',
        'panorama/layout/citadel_ui_build_details.vxml_c','panorama/layout/citadel_ui_build_selector.vxml_c',
        'panorama/layout/tooltips/citadel_tooltip_mod_details.vxml_c',
        'panorama/scripts/dlt_build_browser.vjs_c','panorama/scripts/dlt_build_text.vjs_c',
        'panorama/scripts/dlt_build_transport.vjs_c','panorama/styles/dlt_build_text.vcss_c'})
assert set(vpk.entries)==expected, set(vpk.entries) ^ expected
for key in vpk.entries:vpk.read(key)
assert len((package/'pairing.key').read_text().strip())==48
manifest=json.loads((package/'build-manifest.json').read_text(encoding='utf-8-sig'))
assert manifest['nativeBubbleTemplate']['translationLabelsAdded']==1 and not manifest['nativeBubbleTemplate']['nativeControlsReparented']
for entry in manifest['artifacts']:
    assert hashlib.sha256((package/entry['file']).read_bytes()).hexdigest().lower()==entry['sha256'].lower(),entry['file']
for file in package.rglob('*'):
    if file.is_file():assert not re.search(rb'sk-tp-[A-Za-z0-9_=\-]{20,}',file.read_bytes()),'provider credential found in package'
identity=json.loads((package/'build-info.json').read_text(encoding='utf-8-sig'))
assert identity==info and identity['buildId'].encode() in vpk.read('panorama/scripts/dlt_chat.vjs_c')
assert identity['version']==version and identity['buildId']==manifest['buildId'] and (package/'Launch-Admin.cmd').is_file(), 'runtime identity and admin launcher must match complete package'
marker,source=('installedLiteVersion','view.currentVersion') if lite else ('buildStatus','d.buildId')
assert marker in (package/'wwwroot/index.html').read_text(encoding='utf-8') and source in (package/'wwwroot/app.js').read_text(encoding='utf-8'), 'settings must display the actual backend build rather than a stale static version'
lexicon=(root/'artifacts/chat/MessageTerms.tsv').read_bytes()
chat=json.loads((package/'chat-terms-provenance.json').read_bytes())
assert chat['outputBytes']==len(lexicon) and chat['outputSha256']==hashlib.sha256(lexicon).hexdigest()
assert chat['mode']=='community+client' and exe.count(lexicon)==1
result={'passed':12,'vpkEntries':len(vpk.entries),'exeMiB':round(len(exe)/1024**2,2),'vpkBytes':(package/'dlt_translate_dir.vpk').stat().st_size,'credentialScan':'No sk-tp- credentials in package'}
(root/'artifacts/package-tests.json').write_text(json.dumps(result,indent=2),encoding='utf-8')
print(result)
