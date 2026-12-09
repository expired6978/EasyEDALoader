"""Independent readers for Altium SchLib / PcbLib files (OLE compound documents).

Written from the file format, not from the plugin's code, so they can check what the plugin
actually saved: every schematic pin with its part, name and designator, each component's
footprint pin map (map definers), and every footprint's pad designators.
"""
import re
import struct

import olefile


def _records(data):
    """SchLib Data stream: [uint32 size|type<<24][payload] repeated."""
    i = 0
    while i + 4 <= len(data):
        n = struct.unpack_from('<I', data, i)[0]
        i += 4
        size, kind = n & 0xFFFFFF, n >> 24
        yield kind, data[i:i + size]
        i += size


def _text_record(payload):
    text = payload.rstrip(b'\x00').decode('latin-1')
    fields = {}
    for kv in text.strip('|').split('|'):
        if '=' in kv:
            k, v = kv.split('=', 1)
            k = k.upper()
            if k.startswith('%UTF8%'):
                k = k[6:]
                v = v.encode('latin-1').decode('utf-8', 'replace')
            fields[k] = v
    return fields


def _pascal(buf, i):
    n = buf[i]
    return buf[i + 1:i + 1 + n].decode('latin-1'), i + 1 + n


def _binary_pin(p):
    """Binary pin record (RECORD=2)."""
    i = 0
    record = struct.unpack_from('<i', p, i)[0]; i += 4
    assert record == 2, record
    i += 1                                    # unknown
    owner_part = struct.unpack_from('<h', p, i)[0]; i += 2
    i += 1                                    # display mode
    i += 4                                    # symbol inner/outer edge, inside, outside
    _, i = _pascal(p, i)                      # description
    i += 1                                    # formal type
    electrical = p[i]; i += 1
    conglomerate = p[i]; i += 1
    length = struct.unpack_from('<h', p, i)[0]; i += 2
    x, y = struct.unpack_from('<hh', p, i); i += 4
    i += 4                                    # colour
    name, i = _pascal(p, i)
    designator, i = _pascal(p, i)
    return {'part': owner_part, 'name': name, 'designator': designator, 'x': x, 'y': y,
            'length': length, 'electrical': electrical, 'conglomerate': conglomerate}


def read_schlib(path):
    """Returns {libref: {'params', 'pins', 'models', 'definers', 'part_count'}}."""
    ole = olefile.OleFileIO(path)
    out = {}
    for entry in ole.listdir():
        if len(entry) != 2 or entry[1] != 'Data':
            continue
        comp = {'params': {}, 'pins': [], 'models': [], 'definers': [], 'part_count': None}
        current_model = None
        for kind, payload in _records(ole.openstream(entry).read()):
            if kind == 1:
                comp['pins'].append(_binary_pin(payload))
                continue
            f = _text_record(payload)
            rec = f.get('RECORD')
            if rec == '1':
                comp['libref'] = f.get('LIBREFERENCE')
                comp['part_count'] = int(f.get('PARTCOUNT', '1')) - 1  # stored as parts + 1
            elif rec == '2':
                comp['pins'].append({'part': int(f.get('OWNERPARTID', '1')), 'name': f.get('NAME', ''),
                                     'designator': f.get('DESIGNATOR', ''), 'text_record': True})
            elif rec == '41':
                comp['params'][f.get('NAME')] = f.get('TEXT', '')
            elif rec == '45':
                current_model = {'name': f.get('MODELNAME'), 'type': f.get('MODELTYPE'),
                                 'current': f.get('ISCURRENT') == 'T'}
                comp['models'].append(current_model)
            elif rec == '47':
                count = int(f.get('DESIMPCOUNT', '0'))
                comp['definers'].append({
                    'model': current_model['name'] if current_model else None,
                    'interface': f.get('DESINTF'),
                    'pads': [f.get(f'DESIMP{k}', '').strip() for k in range(count)],
                })
        out[comp.get('libref') or entry[0]] = comp
    return out


# PcbLib primitives: object id -> number of length-prefixed blocks that follow it.
_PCB_BLOCKS = {1: 1, 2: 6, 3: 1, 4: 1, 5: 2, 6: 1, 11: 1, 12: 1}


def read_pcblib_pads(path):
    """Returns {footprint name: [pad designators]} from each footprint's Data stream."""
    ole = olefile.OleFileIO(path)
    out = {}
    for entry in ole.listdir():
        if len(entry) != 2 or entry[1] != 'Data' or entry[0] in ('Library', 'FileHeader'):
            continue
        data = ole.openstream(entry).read()
        i = 0
        n = struct.unpack_from('<I', data, i)[0]; i += 4
        name, _ = _pascal(data[i:i + n], 0); i += n
        pads = []
        ok = True
        while i < len(data):
            kind = data[i]; i += 1
            blocks = _PCB_BLOCKS.get(kind)
            if blocks is None:
                ok = False
                break
            for b in range(blocks):
                size = struct.unpack_from('<I', data, i)[0] & 0xFFFFFF; i += 4
                if kind == 2 and b == 0:
                    pads.append(_pascal(data[i:i + size], 0)[0])
                i += size
        out[name] = {'pads': pads, 'parsed': ok and i == len(data)}
    return out
