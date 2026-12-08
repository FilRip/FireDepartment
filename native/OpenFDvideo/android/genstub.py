#!/usr/bin/env python3
"""Fabrique des bibliothèques « stub » Android (comme le NDK) à partir des listes de symboles de bionic (*.map.txt) :
seulement les symboles publics de l'architecture, apparus au plus tard au niveau d'API demandé, avec leurs versions."""
import re, sys
def parse_tags(c):
    tags = {}
    for t in c.split():
        k, _, v = t.partition('=')
        tags[k] = v
    return tags
def wanted(tags, arch, api):
    archs = {'arm', 'arm64', 'x86', 'x86_64', 'riscv64'}
    listed = [t for t in tags if t in archs]
    if listed and arch not in listed:
        return False
    for bad in ('apex', 'llndk', 'systemapi', 'platform-only'):
        if bad in tags:
            return False
    for key in ('introduced-' + arch, 'introduced'):
        if key in tags:
            v = tags[key]
            n = int(v) if v.isdigit() else {'L': 21, 'M': 23, 'N': 24, 'O': 26, 'P': 28, 'Q': 29, 'R': 30}.get(v, 99)
            return n <= api
    return True
def main(mapfile, arch, api, out_c, out_ver):
    blocks = []
    cur = None
    for line in open(mapfile):
        raw = line.rstrip('\n')
        code, _, comment = raw.partition('#')
        code = code.strip()
        m = re.match(r'^([A-Za-z0-9_]+)\s*\{$', code)
        if m:
            cur = {'name': m.group(1), 'tags': parse_tags(comment), 'syms': []}
            continue
        if cur is None:
            continue
        if code.startswith('}'):
            blocks.append(cur)
            cur = None
            continue
        if code in ('global:', 'local:', '*;', ''):
            continue
        if code.endswith(';'):
            cur['syms'].append((code[:-1].strip(), parse_tags(comment)))
    c = ['/* stub généré par genstub.py : ne sert qu\'à l\'édition des liens */']
    v = []
    seen = set()
    for b in blocks:
        n = b['name']
        if n.endswith('_PRIVATE') or n.endswith('_PLATFORM') or n.endswith('_DEPRECATED'):
            continue
        if not wanted(b['tags'], arch, api):
            continue
        syms = [(s, t) for s, t in b['syms'] if wanted(t, arch, api) and s not in seen]
        v.append(n + ' {\n  global:\n' + ''.join(f'    {s};\n' for s, _ in syms) + ('  local:\n    *;\n' if not v else '') + '};\n')
        for s, t in syms:
            seen.add(s)
            c.append(f'int {s} = 0;' if 'var' in t else f'void {s}(void) {{}}')
    open(out_c, 'w').write('\n'.join(c) + '\n')
    open(out_ver, 'w').write('\n'.join(v))
    print(f'{mapfile}: {len(seen)} symboles')
if __name__ == '__main__':
    main(sys.argv[1], sys.argv[2], int(sys.argv[3]), sys.argv[4], sys.argv[5])
