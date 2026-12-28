"""Read ordinary and delayed imports of Win32/64 programs, without loading them.
Example: python -B check_pe.py path/to/install --out report.txt
Uses only Python 3 and the local Windows DLL inventory. Does not cover LoadLibrary.
"""
import argparse
from collections import Counter, defaultdict
from pathlib import Path
import os, re, struct, sys

MACHINES = {0x014c: 'x86', 0x8664: 'x64', 0xaa64: 'arm64'}
RUNTIME = re.compile(r'^(vcruntime|concrt|msvcp\d|msvcr\d|mfc\d|vcomp\d|hostfxr|hostpolicy|coreclr|clrjit|mscoree|ucrtbased).*\.dll$', re.I)


def scan(path):
    b = path.read_bytes()

    def le(addr, fmt='I'):
        return struct.unpack_from('<' + fmt, b, addr)[0]

    fh = le(60)
    if b[:2] != b'MZ' or b[fh:fh+4] != b'PE\0\0':
        raise ValueError('Invalid PE')
    machine = MACHINES[le(fh + 4, 'H')]
    opt = fh + 24
    magic = le(opt, 'H')
    if magic not in (0x10b, 0x20b):
        raise ValueError('Unknown OptionalHeader magic')
    is64 = magic == 0x20b
    base = le(opt + 24, 'Q') if is64 else le(opt + 28)
    directories = opt + (112 if is64 else 96)
    sec_table = opt + le(fh + 20, 'H')
    sections = [struct.unpack_from('<IIII', b, sec_table + n * 40 + 8)
                for n in range(le(fh + 6, 'H'))]

    def rva(addr):
        for _, va, size, raw in sections:
            if va <= addr < va + size:
                return raw + (addr - va)
        raise ValueError('Unmapped virtual address')

    imports = []
    for idx, step, pos in [(1, 20, 12), (13, 32, 4)]:
        if le(directories - 4) <= idx:
            continue
        entry = le(directories + 8 * idx)
        if not entry:
            continue
        addr = rva(entry)
        while le(addr + pos):
            val = le(addr + pos)
            if idx == 13 and not (le(addr) & 1):
                val -= base
            n = rva(val)
            name = b[n:b.index(b'\0', n)].decode('ascii').lower()
            imports.append((name, idx == 13))
            addr += step
    return machine, imports


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument('root', type=Path)
    p.add_argument('--out', type=Path, help='Also save the UTF-8 report here')
    args = p.parse_args()
    if not args.root.is_dir():
        p.error('Specify an existing installation directory')
    windir = Path(os.environ['SystemRoot'])
    system = {m: {x.name.lower() for x in (windir / ('SysWOW64' if m == 'x86' else 'System32')).iterdir() if x.suffix.lower() in {'.dll','.drv'}}
              for m in MACHINES.values()}
    entries, providers, imports, issues = {}, set(), defaultdict(list), []
    for f in sorted(args.root.rglob('*')):
        if f.suffix.lower() not in {'.dll', '.exe'} or not f.is_file():
            continue
        rel = f.relative_to(args.root).as_posix()
        try:
            m, names = scan(f)
        except (ValueError, KeyError, struct.error) as exc:
            issues.append(f'{rel}: {exc}')
            continue
        entries[rel] = m
        providers.add((m, f.name.lower()))
        for name, delay in names:
            imports[(m, name)].append((rel, delay))
    if not entries:
        p.error('No readable PE files')
    details = []
    runtime = set()
    for (m, name), consumers in sorted(imports.items()):
        if (m, name) in providers:
            origin = 'bundled'
        elif name.startswith(('api-ms-win-', 'ext-ms-win-')):
            origin = 'Windows API set'
        elif RUNTIME.match(name):
            origin = 'external runtime'
            runtime.add(name)
        elif name in system[m]:
            origin = 'Windows directory'
        else:
            origin = 'unknown'
        if origin in {'external runtime', 'unknown'}:
            issues.append(f'{m} {name}: {origin}, imported by {", ".join(f for f, _ in consumers)}')
        details.append(f'{m} {name}: {origin} ({len(consumers)} imports)')
        for f, delay in consumers:
            if delay:
                details.append('  delay loaded by ' + f)
    machines = ', '.join(f'{m}={n}' for m, n in sorted(Counter(entries.values()).items()))
    lines = [
        'PE dependency inventory | ' + args.root.resolve().name,
        f'{len(entries)} binaries ({machines}), {sum(map(len, imports.values()))} ordinary + delayed imports, {len(set(n for _, n in imports))} unique DLL names.',
        'External Visual C++ or CLR imports: ' + (', '.join(sorted(runtime)) or 'none'),
        'Findings: ' + str(len(issues)), *issues,
        'Scope: static PE imports only. Windows directories reflect this machine. Availability by filename is not a loader test.',
        'Windows 10/11 includes the Universal CRT. Only the optional Sigua web login requires WebView2.',
        '', *details]
    report = '\n'.join(lines) + '\n'
    print(report, end='')
    if args.out:
        args.out.write_text(report, encoding='utf-8')
    return 1 if issues else 0


if __name__ == '__main__':
    sys.exit(main())
