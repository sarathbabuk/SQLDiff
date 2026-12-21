import argparse, json, shutil
from pathlib import Path
from datetime import datetime, timezone

parser = argparse.ArgumentParser()
parser.add_argument('--output', required=True)
parser.add_argument('--licenses', required=True)
args = parser.parse_args()
root = Path(__file__).resolve().parent.parent
licenses = Path(args.licenses); licenses.mkdir(parents=True, exist_ok=True)
components = {}
for assets in root.glob('SQLDiff.*/obj/project.assets.json'):
    data = json.loads(assets.read_text(encoding='utf-8-sig'))
    folders = [Path(p) for p in data.get('packageFolders', {})]
    for identity, metadata in data.get('libraries', {}).items():
        if metadata.get('type') != 'package': continue
        name, version = identity.rsplit('/', 1)
        key = f'pkg:nuget/{name}@{version}'
        components[key] = dict(name=name, version=version, ecosystem='nuget', purl=key, source=f'https://www.nuget.org/packages/{name}/{version}')
        for folder in folders:
            package = folder / metadata.get('path', identity.lower())
            if not package.exists(): continue
            destination = licenses / 'nuget' / name / version
            for file in package.iterdir():
                if file.is_file() and (file.name.lower().startswith(('license','notice')) or file.suffix == '.nuspec'):
                    destination.mkdir(parents=True, exist_ok=True); shutil.copyfile(file, destination / file.name)
lock = json.loads((root/'SQLDiff.Client/package-lock.json').read_text(encoding='utf-8'))
for relative, metadata in lock.get('packages', {}).items():
    if not relative: continue
    name = relative.split('node_modules/')[-1]; version = metadata.get('version', '')
    key = f'pkg:npm/{name}@{version}'
    components[key] = dict(name=name, version=version, ecosystem='npm', purl=key, license=metadata.get('license'), integrity=metadata.get('integrity'))
    package = root/'SQLDiff.Client'/relative
    if package.is_dir():
        for file in package.iterdir():
            if file.is_file() and file.name.lower().startswith(('license','notice','copyright')):
                destination = licenses/'npm'/name/version; destination.mkdir(parents=True,exist_ok=True); shutil.copyfile(file,destination/file.name)
Path(args.output).write_text(json.dumps(dict(generatedUtc=datetime.now(timezone.utc).isoformat(), components=sorted(components.values(),key=lambda c:c['purl'])),indent=2),encoding='utf-8')
print(f'Inventoried {len(components)} locked components with available license notices.')
