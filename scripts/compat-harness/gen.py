#!/usr/bin/env python3
"""Generate names + cases for the v2/v3 harness from a lambda-boss checkout.
Mirrors addin/lambda-boss.AddinTests/LambdaHarnessTests.cs (YAML scalars stay strings, as
YamlDotNet gives them for List<object>; setup cell values get ConvertScalar).
Usage: gen.py <repo> <outdir>"""
import json, os, re, sys, glob
import yaml

repo, out = sys.argv[1], sys.argv[2]
lam = os.path.join(repo, 'lambdas')


def strip(content):
    s = re.sub(r'/\*.*?\*/', '', content, flags=re.S)
    return re.sub(r'//[^\r\n]*', '', s)


def parse_lambda(path):
    s = strip(open(path, encoding='utf-8').read())
    m = re.search(r'^\s*(\w+)\s*=\s*LAMBDA\s*\(', s, re.M)
    name = m.group(1)
    op = m.end() - 1
    kw = s[:op].rstrip().upper().rfind('LAMBDA')
    depth, i, end = 0, op, -1
    while i < len(s):
        c = s[i]
        if c == '"':
            i += 1
            while i < len(s):
                if s[i] == '"':
                    if i + 1 < len(s) and s[i + 1] == '"':
                        i += 2
                        continue
                    break
                i += 1
            i += 1
            continue
        if c == '(':
            depth += 1
        elif c == ')':
            depth -= 1
            if depth == 0:
                end = i
                break
        i += 1
    raw = s[kw:end + 1]
    lines = [l.rstrip('\r').strip() for l in raw.split('\n')]
    return name, '=' + ' '.join(l for l in lines if l).strip()


def parse_const(path):
    s = strip(open(path, encoding='utf-8').read()).strip()
    m = re.match(r'^\s*(\w+)\s*=\s*(.+);\s*$', s, re.S)
    lines = [l.rstrip('\r').strip() for l in m.group(2).split('\n')]
    return m.group(1), '=' + ' '.join(l for l in lines if l).strip()


def conv_scalar(v):
    if isinstance(v, str):
        if re.fullmatch(r'\s*[+-]?\d+\s*', v):
            try:
                n = int(v)
                if -2**63 <= n < 2**63:
                    return n
            except ValueError:
                pass
        try:
            if re.fullmatch(r'\s*[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?\s*', v):
                return float(v)
        except ValueError:
            pass
        if v.strip().lower() in ('true', 'false'):
            return v.strip().lower() == 'true'
    return v


def conv_cells(raw):
    if isinstance(raw, list) and raw and isinstance(raw[0], list):
        return [[conv_scalar(c) if c != '' else '' for c in row] for row in raw]
    if isinstance(raw, list):
        return {'__flat__': raw}
    return conv_scalar(raw) if raw is not None else ''


def fmt_arg(a):
    if isinstance(a, str):
        return a[1:] if a.startswith('=') else '"' + a + '"'
    return str(a)


names = []
for p in sorted(glob.glob(os.path.join(lam, '**', '*.lambda'), recursive=True)):
    n, f = parse_lambda(p)
    names.append({'name': n, 'formula': f, 'file': os.path.relpath(p, repo)})
for p in sorted(glob.glob(os.path.join(lam, '**', '*.const'), recursive=True)):
    n, f = parse_const(p)
    names.append({'name': n, 'formula': f, 'file': os.path.relpath(p, repo)})

cases = []
for y in sorted(glob.glob(os.path.join(lam, '**', '*.tests.yaml'), recursive=True)):
    lp = y.replace('.tests.yaml', '.lambda')
    if not os.path.exists(lp):
        continue
    name, _ = parse_lambda(lp)
    suite = yaml.load(open(y, encoding='utf-8'), Loader=yaml.BaseLoader) or {}
    for i, t in enumerate(suite.get('tests') or []):
        args = t.get('args') or []
        setup = t.get('setup') or None
        st = None
        if setup:
            st = {'cells': [{'address': c['address'], 'values': conv_cells(c.get('values'))}
                            for c in (setup.get('cells') or [])],
                  'names': [{'name': n['name'], 'refers_to': n['refers_to']}
                            for n in (setup.get('names') or [])]}
        cases.append({'id': f'{name}#{i}', 'lambda': name, 'file': os.path.relpath(lp, repo),
                      'test': t.get('name', ''),
                      'formula': f'={name}(' + ','.join(fmt_arg(a) for a in args) + ')',
                      'setup': st, 'expected': t.get('expected', ''),
                      'expected_type': t.get('expected_type', '')})

os.makedirs(out, exist_ok=True)
with open(os.path.join(out, 'names.jsonl'), 'w', encoding='utf-8') as f:
    for n in names:
        f.write(json.dumps(n, ensure_ascii=True) + '\n')
with open(os.path.join(out, 'cases.jsonl'), 'w', encoding='utf-8') as f:
    for c in cases:
        f.write(json.dumps(c, ensure_ascii=True) + '\n')
print(f'{len(names)} names, {len(cases)} cases')
