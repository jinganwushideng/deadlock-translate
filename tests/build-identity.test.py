import importlib.util
import json
from pathlib import Path
import sys
import tempfile
from unittest.mock import patch

root=Path(__file__).resolve().parents[1]
sys.path.insert(0,str(root/'scripts'))
import build_identity

checks=0
def check(value,name):
    global checks
    assert value,name
    checks+=1
    print('PASS '+name)

actual=build_identity.stamp(check=True)
check(actual==build_identity.identity(),'generated identities are current and stable')
check(actual['buildId'] in (root/'src/Bridge/BuildInfo.Generated.cs').read_text(encoding='utf-8'),'backend identity matches')
revision = json.loads((root/'version.json').read_text(encoding='utf-8-sig'))['featureRevision']
check('FeatureRevision = '+json.dumps(revision)+';' in (root/'src/Bridge/BuildInfo.Generated.cs').read_text(encoding='utf-8'),
      'runtime feature revision follows the package version metadata')
check(actual['buildId'] in (root/'mod/panorama/scripts/dlt_chat.js').read_text(encoding='utf-8'),'game identity matches')
with tempfile.TemporaryDirectory() as tmp:
    fixture=Path(tmp)
    (fixture/'version.json').write_text('{"version":"0.6.23"}',encoding='utf-8')
    (fixture/'source.cs').write_bytes(b'class Example {}\r\n')
    (fixture/'build-info.json').write_text('{}',encoding='utf-8')
    with patch.object(build_identity,'public_files',lambda _:sorted(fixture.iterdir())):
        before=build_identity.identity(fixture)
        (fixture/'source.cs').write_bytes(b'class Example {}\n')
        check(before==build_identity.identity(fixture),'Windows line endings do not invent another revision')
        for name in ('layout.xml','launch.cmd','app.manifest','ci.yml','terms.tsv','.gitignore','.gitattributes','LICENSE','NOTICE'):
            file=fixture/name;file.write_bytes(b'fixture\r\nsecond line\r\n');with_windows=build_identity.identity(fixture)
            file.write_bytes(b'fixture\nsecond line\n')
            check(with_windows==build_identity.identity(fixture),'Git line-ending normalization preserves identity for '+name)
        before=build_identity.identity(fixture)
        (fixture/'build-info.json').write_text('{"buildId":"arbitrary-generated-value"}',encoding='utf-8')
        check(before==build_identity.identity(fixture),'generated identity cannot recursively change its own hash')
        (fixture/'source.cs').write_text('class Example { int changed; }',encoding='utf-8')
        check(before!=build_identity.identity(fixture),'changed source produces another build identity')
from bundle_chat import assemble, OUTPUT
import shutil

with tempfile.TemporaryDirectory() as tmp:
    sandbox=Path(tmp)
    folder=sandbox/'src/Panorama/Chat'
    shutil.copytree(root/'src/Panorama/Chat',folder)
    entry=folder/'main.js'
    original=entry.read_text('utf8')
    expected=assemble(sandbox)
    check(expected.replace('__BUILD_ID__', actual['buildId'])==(root/OUTPUT).read_text('utf-8-sig'),
          'every authored module is included in the shipped chat script')
    def rejects(reason):
        try:
            assemble(sandbox)
        except ValueError:
            check(True,reason)
            return
        raise AssertionError(reason)

    directive=next(line for line in original.splitlines() if line.startswith('    // @chat '))
    entry.write_text(original.replace(directive,directive+'\n'+directive),'utf8')
    rejects('duplicated module is rejected')
    entry.write_text(original.replace(directive,directive+'-missing'),'utf8')
    rejects('unresolved module is rejected')
    entry.write_text(original.replace(directive,''),'utf8')
    rejects('unlisted module is rejected')
    entry.write_text(original,'utf8')
    module=folder/directive.split()[-1]
    body=module.read_text('utf8')
    module.write_bytes(body.replace('\n','\r\n').encode())
    check(assemble(sandbox)==expected,'mixed LF and CRLF source trees produce the same bundle')
    module.write_text('',encoding='utf8')
    rejects('empty module is rejected')
    module.write_text(body,encoding='utf8')
    (sandbox/'version.json').write_bytes((root/'version.json').read_bytes())
    complete=lambda base:sorted((base/'src/Panorama/Chat').glob('*.js'))+[base/OUTPUT]
    (sandbox/OUTPUT).parent.mkdir(parents=True)
    (sandbox/'src/Bridge').mkdir()
    with patch.object(build_identity,'public_files',complete):
        full=build_identity.stamp(root=sandbox)
        build_identity.stamp(check=True,root=sandbox)
        (sandbox/OUTPUT).write_text('stale\n',encoding='utf8')
        try:
            build_identity.stamp(check=True,root=sandbox)
        except ValueError as ex:
            check('dlt_chat.js' in str(ex) and (sandbox/OUTPUT).read_text()=='stale\n',
                  'check mode detects stale generated script without rewriting it')
        else:
            raise AssertionError('stale generated script was accepted')
        check(full==build_identity.stamp(root=sandbox),'rebuilding a stale output preserves identity')
        module.write_text(body+'// additional source\n',encoding='utf8')
        updated=build_identity.stamp(root=sandbox)
        check(full!=updated and '// additional source' in (sandbox/OUTPUT).read_text('utf8'),
              'a module edit changes both identity and bundle')
        lite=build_identity.stamp(lite=True,root=sandbox)
        check(lite!=updated and lite['buildId'] in (sandbox/OUTPUT).read_text('utf8'),
              'Lite gets its own identifier in the bundle')

print(json.dumps({'passed':checks,'formalBuild':False}))
