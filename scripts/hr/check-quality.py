from pathlib import Path
import subprocess

folders = sorted(p for p in Path('src').rglob('HR') if p.is_dir() and not {'bin', 'obj'}.intersection(p.parts))
files = sorted(path for folder in folders for path in folder.rglob('*.cs'))
if not files:
    raise SystemExit('No HR sources found')

blocks = {}
duplicate = False
for path in files:
    window = []
    for number, line in enumerate(path.read_text(encoding='utf-8-sig').splitlines(), 1):
        line = line.strip()
        if line.startswith(('using ', '//', '*')) or not any(map(str.isalnum, line)):
            continue
        window.append(line)
        if len(window) < 30:
            continue
        key = tuple(window)
        end = f'{path}:{number}'
        if key in blocks and not all(part.endswith(',') for part in key):
            print('Duplicate block ending at', blocks[key], 'and', end)
            duplicate = True
            break
        blocks[key] = end
        window.pop(0)

print('HR sources checked:', len(files))
result = subprocess.run([
    'dotnet', 'format', 'style', 'ShikshaMitra.sln', '--no-restore', '--verify-no-changes',
    '--severity', 'info', '--diagnostics', 'IDE0051', 'IDE0052', 'IDE0059', '--include', *folders,
])
raise SystemExit(result.returncode or int(duplicate))
