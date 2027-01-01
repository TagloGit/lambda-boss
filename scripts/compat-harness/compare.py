#!/usr/bin/env python3
"""Compare v2/v3 harness results; check each against the yaml expectation (mirrors the C#
AssertValuesEqual). Usage: compare.py <dir-with-cases+results>"""
import json, os, re, sys

d = sys.argv[1]
NUM = re.compile(r'^\s*[+-]?(\d[\d,]*\.?\d*|\.\d+)([eE][+-]?\d+)?\s*$')


def load(p):
    out, meta = {}, []
    for l in open(p, encoding='utf-8-sig'):
        l = l.strip()
        if not l:
            continue
        o = json.loads(l)
        if o.get('kind') in ('case', 'probe'):
            out[o['id']] = o
        else:
            meta.append(o)
    return out, meta


def as_str(tag):
    k, _, v = tag.partition(':')
    if k == 'n':
        f = float(v)
        return repr(int(f)) if f.is_integer() and abs(f) < 1e15 else v
    if k == 's':
        return v
    if k == 'b':
        return v
    if k == 'e':
        return str(int(v) - 2146828288)
    if k == 'nest':
        return '<nested:' + v + '>'
    return ''


def num(x):
    if isinstance(x, str) and NUM.match(x):
        return float(x.replace(',', ''))
    return None


def eq(exp, tag):
    a = as_str(tag)
    e, n = num(str(exp)), num(a)
    if e is not None and n is not None:
        return abs(e - n) < 1e-10
    return str(exp) == a


def passes(case, r):
    if r is None or 'err' in r:
        return False
    cells = r.get('cells') or [['z:']]
    if case['expected_type'] == 'array':
        return r['rows'] * r['cols'] > 1
    # eq() treats the text "5" and the number 5 as equal, so "text" checks the type first.
    if case['expected_type'] == 'text' and not all(t.startswith('s:') for row in cells for t in row):
        return False
    exp = case['expected']
    if isinstance(exp, list):
        # The C# harness reads SpillingToRange, so a list expectation needs a real spill.
        if r.get('spill') is False or len(exp) != r['rows']:
            return False
        for i, row in enumerate(exp):
            if isinstance(row, list):
                if len(row) != r['cols']:
                    return False
                if not all(eq(row[j], cells[i][j]) for j in range(len(row))):
                    return False
            elif not eq(row, cells[i][0]):
                return False
        return True
    return eq(exp, cells[0][0])


def sig(r):
    if r is None:
        return 'MISSING'
    if 'err' in r:
        return 'ERR ' + r['err']
    return f"{r['rows']}x{r['cols']} " + json.dumps(r['cells'])


cases = [json.loads(l) for l in open(os.path.join(d, 'cases.jsonl'))]
r2, m2 = load(os.path.join(d, 'results-v2.jsonl'))
r3, m3 = load(os.path.join(d, 'results-v3.jsonl'))
print('v2 meta', m2[:2], [m for m in m2 if m['kind'] != 'meta'][-1:])
print('v3 meta', m3[:2], [m for m in m3 if m['kind'] != 'meta'][-1:])
for want, m in ((2, m2), (3, m3)):
    got = next((x.get('compat') for x in m if x.get('kind') == 'meta'), None)
    if got != want:
        sys.exit(f'results-v{want}: workbook compatibility version is {got}, not {want}')
for k in ('inject-fail',):
    for m in m2 + m3:
        if m['kind'] == k:
            print(k, m)
for pid in sorted(x for x in r2 if x.startswith('probe')):
    print(pid, r2[pid].get('formula'), '\n   v2', sig(r2[pid]), '\n   v3', sig(r3.get(pid)))

fail2 = fail3 = 0
diffs = []
by_lambda = {}
for c in cases:
    a, b = r2.get(c['id']), r3.get(c['id'])
    p2, p3 = passes(c, a), passes(c, b)
    fail2 += not p2
    fail3 += not p3
    if sig(a) != sig(b) or p2 != p3:
        diffs.append((c, a, b, p2, p3))
        by_lambda.setdefault(c['lambda'], []).append(c['id'])
    elif not p2:
        print(f"FAIL-BOTH {c['id']} {c['test']!r} {c['formula'][:120]}\n   exp {json.dumps(c['expected'])[:200]}\n   got {sig(a)[:200]}")

print(f'\ncases {len(cases)}; fail v2 {fail2}; fail v3 {fail3}; differ {len(diffs)} in {len(by_lambda)} lambdas')
for c, a, b, p2, p3 in diffs:
    print(f"\nDIFF {c['id']} [{c['test']}] pass v2={p2} v3={p3}\n  f  {c['formula'][:300]}\n  exp {json.dumps(c['expected'])[:300]}\n  v2 {sig(a)[:400]}\n  v3 {sig(b)[:400]}")
slow = []
for c in cases:
    a, b = r2.get(c['id']) or {}, r3.get(c['id']) or {}
    if a.get('ms') and b.get('ms') and b['ms'] > 3 * a['ms'] and b['ms'] - a['ms'] > 200:
        slow.append((c['id'], a['ms'], b['ms']))
print('\nslower under v3 (>3x and >200ms):', slow)
