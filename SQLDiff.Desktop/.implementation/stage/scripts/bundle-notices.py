"""Embed available third-party notices in a single-EXE distribution, without network access."""
import argparse
import json
import subprocess
import sys
import zipfile
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument('--output', required=True)
args = parser.parse_args()
root = Path(__file__).resolve().parent.parent
output = Path(args.output).resolve()
work = output.parent / 'obj' / 'notices-bundle'
work.mkdir(parents=True, exist_ok=True)
inventory = work / 'component-inventory.json'
licenses = work / 'licenses'
subprocess.run([sys.executable, str(root / 'scripts/component-inventory.py'), '--output', str(inventory), '--licenses', str(licenses)], check=True)
data = json.loads(inventory.read_text(encoding='utf-8'))
data.pop('generatedUtc', None)
entries = {'component-inventory.json': json.dumps(data, indent=2, sort_keys=True).encode('utf-8')}
for name in ['README.md', 'THIRD-PARTY-NOTICES.md', 'docs/MULTI-PROVIDER-PREVIEW.md']:
    entries[name] = (root / name).read_bytes()
for file in sorted(licenses.rglob('*')):
    if file.is_file(): entries['licenses/' + file.relative_to(licenses).as_posix()] = file.read_bytes()
temporary = output.with_suffix('.zip.tmp')
with zipfile.ZipFile(temporary, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
    for name, content in sorted(entries.items()):
        info = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
        info.compress_type = zipfile.ZIP_DEFLATED
        archive.writestr(info, content)
if output.exists() and output.read_bytes() == temporary.read_bytes(): temporary.unlink()
else: temporary.replace(output)
print(f'Bundled {len(entries)} notice/inventory files in {output.name}.')
