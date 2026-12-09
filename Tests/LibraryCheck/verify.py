"""End-to-end check of an EasyEDA Loader+ library against EasyEDA's own pin data.

For every imported part it works out, from the saved .SchLib / .PcbLib alone, which footprint
pad each schematic pin really connects to (pin designators plus the footprint model's pin map),
and compares that with EasyEDA's symbol (pin number = pad, pin name = function). The role rules
here are written independently of the plugin's code.

usage: python3 verify.py <SchLib> <PcbLib> <easyeda json>...
"""
import json
import os
import re
import sys

import os
sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from altium_libs import read_pcblib_pads, read_schlib

ANODE = {'A', 'ANODE', '+', 'AN'}
CATHODE = {'K', 'C', 'CATHODE', '-', 'KA', 'CA'}

# What the plugin is expected to decide for the test parts (None = keep the EasyEDA symbol).
EXPECTED_TEMPLATE = {
    'C25744': 'RES', 'C17168': 'RES', 'C25900': 'RES',
    'C307331': 'CAP', 'C15849': 'CAP', 'C52923': 'CAP',
    'C7171': 'CAP_POL', 'C16133': 'CAP_POL?', 'C72477': 'CAP_POL?', 'C46550467': 'CAP_POL?',
    'C602032': 'IND', 'C1015': 'FB', 'C76891': 'FB',
    'C8678': 'SCHOTTKY', 'C81598': 'DIODE', 'C95872': 'DIODE', 'C2128': 'DIODE',
    'C173407': 'ZENER', 'C113952': None, 'C908809': None, 'C136167': None, 'C3008120': 'TVS',
    'C2286': 'LED', 'C12624': 'LED', 'C37704': None, 'C47546': None,
    'C20917': 'NMOS', 'C19632011': 'NMOS', 'C15127': 'PMOS', 'C5364298': 'NMOS',
    'C49353146': 'NMOS', 'C369599': 'NMOS', 'C2830320': 'NMOS', 'C5224316': 'PMOS',
    'C2849575': None, 'C36220': 'PMOS', 'C534596': None, 'C383203': None, 'C6186': None,
    'C193012': None, 'C784540': None,
}


def role(template, name, dual):
    """The template pin (part, name) an EasyEDA pin must connect to, or a set for shared pins."""
    n = re.sub(r'\s+', '', name.upper())
    if template in ('RES', 'CAP', 'IND', 'FB'):
        return None  # non-polar: checked separately
    if template == 'CAP_POL':
        if n in ('+', '-'):
            return {(1, n)}
        return 'PLUS_MARK'
    if template in ('DIODE', 'SCHOTTKY', 'ZENER', 'TVS', 'LED'):
        return {(1, 'A')} if n in ANODE else {(1, 'K')} if n in CATHODE else 'UNKNOWN'
    if template in ('NMOS', 'PMOS'):
        n = re.sub(r'^(D\(TAB\)|TAB\(D\)|D/TAB)$', 'D', n)
        out = set()
        for piece in re.split(r'[/,&]', n):
            m = re.fullmatch(r'(G|GATE|S|SOURCE|D|DRAIN)(\d)?', piece)
            if not m:
                return 'UNKNOWN'
            r = m.group(1)[0]
            if dual:
                ch = int(m.group(2)) if m.group(2) else 0
                out |= {(1, r), (2, r)} if ch == 0 else {(ch, r)}
            else:
                out.add((1, r))
        return out
    return 'UNKNOWN'


def _pin(raw):
    g = [x.split('~') for x in raw.split('^^')]
    return {'num': g[0][3].strip(), 'label': g[4][4].strip() if len(g) > 4 else '',
            'name': g[3][4].strip(), 'x': float(g[0][4]), 'y': float(g[0][5])}


def _plus(part):
    """Pad nearest each drawn '+' (two short crossing lines): list of pad numbers or '?'."""
    segs = []
    for pl in part['pl']:
        v = [float(t) for t in re.split(r'[ ,]+', pl.split('~')[1].strip()) if t]
        if len(v) == 4:
            segs.append(((v[0], v[1]), (v[2], v[3])))
    short = [s for s in segs if abs(s[0][0] - s[1][0]) + abs(s[0][1] - s[1][1]) <= 8]
    hs = [s for s in short if s[0][1] == s[1][1] and s[0][0] != s[1][0]]
    vs = [s for s in short if s[0][0] == s[1][0] and s[0][1] != s[1][1]]
    pins = [_pin(r) for r in part['pins']]
    marks = []
    for h in hs:
        cx, cy = (h[0][0] + h[1][0]) / 2, h[0][1]
        if not any(abs(v[0][0] - cx) < 0.6 and abs((v[0][1] + v[1][1]) / 2 - cy) < 0.6 for v in vs):
            continue
        d = sorted((((p['x'] - cx) ** 2 + (p['y'] - cy) ** 2) ** 0.5, p['num']) for p in pins)
        marks.append(d[0][1] if len(d) == 1 or d[0][0] <= 0.5 * d[1][0] else '?')
    return marks


def from_raw(raw):
    """EasyEDA API extract -> {'parts': [[(num, label, name)]], 'f': pads, 'plus': pad or None}."""
    subs = [s for s in raw['subs'] if s['pins']]
    if subs:
        nos = [s.get('sub_no') for s in subs]
        try:
            ints = [int(n) for n in nos]
            if len(set(ints)) == len(ints):
                subs = [s for _, s in sorted(zip(ints, subs), key=lambda t: t[0])]
        except (TypeError, ValueError):
            pass
        parts = subs
    else:
        parts = [raw['top']]
    out = {'parts': [[(_pin(r)['num'], _pin(r)['label'], _pin(r)['name']) for r in p['pins']] for p in parts],
           'f': raw['pads'], 'has_top_pins': bool(raw['top']['pins']) and bool(subs)}
    marks = _plus(parts[0]) if len(parts) == 1 else []
    out['plus'] = marks[0] if len(marks) == 1 else ('?' if marks else None)
    return out


def main(schlib, pcblib, ee_files):
    ee = {}
    for f in ee_files:
        for k, v in json.load(open(f)).items():
            if 'top' in v:
                ee[k] = from_raw(v)
            elif 'parts' in v:
                ee[k] = {'parts': [[tuple(pin) for pin in part] for part in v['parts']],
                         'f': v['f'], 'plus': v.get('plus')}
            else:
                ee[k] = {'parts': [[(n, '', nm) for n, nm in v['p']]], 'f': v['f'], 'plus': v.get('plus')}
    lib = read_schlib(schlib)
    pads_by_fp = read_pcblib_pads(pcblib)
    failures = 0
    for libref, comp in sorted(lib.items()):
        if libref.startswith('_TEMPLATE_'):
            continue
        lcsc = comp['params'].get('LCSC Part #')
        template = (comp['params'].get('EEL+ Template') or '').replace('_TEMPLATE_', '') or None
        problems = []
        fp = next((m['name'] for m in comp['models'] if m['type'] == 'PCBLIB'), None)
        fp_pads = pads_by_fp.get(fp, {}).get('pads')
        if fp_pads is None:
            problems.append(f'footprint {fp} not found in PcbLib')
        definers = {d['interface']: d['pads'] for d in comp['definers'] if d['pads']}

        def pads_of(designator):
            return definers.get(designator) or [designator]

        if template is not None:
            seen = {}
            for pin in comp['pins']:
                key = (pin['part'], pin['name'].upper())
                seen[key] = seen.get(key, 0) + 1
            dups = [k for k, v in seen.items() if v > 1]
            if dups:
                problems.append(f'duplicate template pins {dups}')

        # pad -> set of (part, pin name) that connect to it
        actual = {}
        for pin in comp['pins']:
            for pad in pads_of(pin['designator']):
                actual.setdefault(pad, set()).add((pin['part'], pin['name'].upper()))

        data = ee.get(lcsc)
        if data is None:
            print(f'SKIP {libref} ({lcsc}): no EasyEDA reference data')
            continue
        # (part, pad, name) for every EasyEDA pin
        ee_parts = data['parts']
        ee_pins3 = [(i + 1, num, name) for i, part in enumerate(ee_parts) for num, _, name in part]
        ee_pins = [(num, name) for _, num, name in ee_pins3]
        ee_pads = {num for num, _ in ee_pins}
        if any(label and label != num for part in ee_parts for num, label, _ in part):
            problems.append('EasyEDA pin number and label differ: the plugin should have refused this part')

        exp = EXPECTED_TEMPLATE.get(lcsc, template)
        if exp == 'CAP_POL?':
            exp = template if template in ('CAP_POL', None) else 'CAP_POL or none'
        if exp != template:
            problems.append(f'template decision {template} != expected {exp}')

        if fp_pads is not None:
            missing = sorted(set(actual) - set(fp_pads))
            if missing:
                problems.append(f'pins connect to pads {missing} that the footprint does not have')
            if sorted(fp_pads) != sorted(data['f']):
                problems.append(f'footprint pads {sorted(fp_pads)} != EasyEDA footprint {sorted(data["f"])}')

        if set(actual) != ee_pads:
            problems.append(f'connected pads {sorted(actual)} != EasyEDA symbol pads {sorted(ee_pads)}')

        if template is None:
            # EasyEDA symbol: exactly EasyEDA's pins, part by part, each on its own pad.
            want = sorted((p, num, name.upper()) for p, num, name in ee_pins3)
            have = sorted((pin['part'], pin['designator'], pin['name'].upper()) for pin in comp['pins'])
            if want != have:
                problems.append(f'pins {have} != EasyEDA {want}')
            if definers:
                problems.append(f'unexpected pin map {definers}')
            if (comp['part_count'] or 1) != len(ee_parts):
                problems.append(f'{comp["part_count"]} parts, EasyEDA has {len(ee_parts)}')
        elif template in ('RES', 'CAP', 'IND', 'FB'):
            ends = [actual.get(num, set()) for num, _ in ee_pins]
            if len(ee_pins) != 2 or any(len(e) != 1 for e in ends) or ends[0] == ends[1]:
                problems.append(f'non-polar pins wrong: {ends}')
        else:
            dual = (comp['part_count'] or 1) >= 2
            if template in ('NMOS', 'PMOS') and (comp['part_count'] or 1) != max(len(ee_parts), 1) \
                    and len(ee_parts) > 1:
                problems.append(f'{comp["part_count"]} parts, EasyEDA has {len(ee_parts)}')
            for part_no, num, name in ee_pins3:
                if len(ee_parts) > 1:
                    # each EasyEDA sub-part is one channel: the name's number, if any, must agree
                    name = re.sub(r'(\d)$', lambda m: m.group(1) if m.group(1) == str(part_no) else 'X', name)
                    name = name if re.search(r'\d$', name) else name + str(part_no)
                want = role(template, name, dual)
                if want == 'PLUS_MARK':
                    plus = data.get('plus')  # pad nearest the drawn "+" (computed independently)
                    want = {(1, '+')} if plus == num else {(1, '-')} if plus else 'UNKNOWN'
                got = actual.get(num, set())
                if want == 'UNKNOWN' or got != want:
                    problems.append(f'pad {num} "{name}" -> {sorted(got)}, expected {want}')

        status = 'OK  ' if not problems else 'FAIL'
        failures += bool(problems)
        mapping = '; '.join(f'{p}->{"/".join(f"{a}:{b}" for a, b in sorted(s))}'
                            for p, s in sorted(actual.items(), key=lambda kv: (len(kv[0]), kv[0])))
        print(f'{status} {lcsc:10s} {libref[:46]:46s} tpl={template or "-":9s} {mapping}')
        for pr in problems:
            print(f'       !! {pr}')
    print(f'\n{failures} part(s) failed')
    return failures


if __name__ == '__main__':
    sys.exit(1 if main(sys.argv[1], sys.argv[2], sys.argv[3:]) else 0)
