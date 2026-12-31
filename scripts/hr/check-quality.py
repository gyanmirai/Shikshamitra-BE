from pathlib import Path
import subprocess
import argparse

parser = argparse.ArgumentParser()
parser.add_argument("--academics", action="store_true")
module = "Academic" if parser.parse_args().academics else "HR"

folders = sorted(p for p in Path('src').rglob(module) if p.is_dir() and not {'bin', 'obj'}.intersection(p.parts))
files = sorted(path for folder in folders for path in folder.rglob('*.cs'))
if not files:
    raise SystemExit(f'No {module} sources found')

blocks = {}
duplicate = 0
large_files = 0
for path in files:
    window = []
    lines = path.read_text(encoding='utf-8-sig').splitlines()
    large_files += len(lines) > 1000
    for number, line in enumerate(lines, 1):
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
            duplicate += 1
            break
        blocks[key] = end
        window.pop(0)

print(f'{module} sources checked: {len(files)}, over 1000 lines: {large_files}, duplicate blocks: {duplicate}', flush=True)
result = subprocess.run([
    'dotnet', 'format', 'style', 'ShikshaMitra.sln', '--no-restore', '--verify-no-changes',
    '--severity', 'info', '--diagnostics', 'IDE0051', 'IDE0052', 'IDE0059', '--include', *folders,
])
raise SystemExit(result.returncode or int(duplicate > 0))
