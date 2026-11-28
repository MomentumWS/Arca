"""Compare the executable's primary Win32 icon resources with the source ICO, bypassing Shell caches."""
import argparse
import hashlib
import json
import struct
from pathlib import Path

def u16(data, offset): return struct.unpack_from('<H', data, offset)[0]
def u32(data, offset): return struct.unpack_from('<I', data, offset)[0]

def icon_frames(path):
    data = path.read_bytes()
    if data[:4] != b'\0\0\1\0': raise ValueError('Invalid ICO header')
    result = []
    for index in range(u16(data, 4)):
        position = 6 + 16 * index
        width, height = data[position], data[position + 1]
        size, offset = u32(data, position + 8), u32(data, position + 12)
        result.append((width or 256, height or 256, data[offset:offset + size]))
    return result

def executable_resources(path):
    data = path.read_bytes()
    pe = u32(data, 0x3c)
    if data[pe:pe + 4] != b'PE\0\0': raise ValueError('Invalid PE header')
    optional = pe + 24
    directory = optional + (112 if u16(data, optional) == 0x20b else 96)
    resource_rva = u32(data, directory + 16)
    sections = pe + 24 + u16(data, pe + 20)
    def file_offset(rva):
        for index in range(u16(data, pe + 6)):
            section = sections + 40 * index
            start = u32(data, section + 12)
            length = max(u32(data, section + 8), u32(data, section + 16))
            if start <= rva < start + length: return u32(data, section + 20) + rva - start
        raise ValueError('Resource RVA outside sections')
    base = file_offset(resource_rva)
    resources = {}
    def visit(relative, parents):
        position = base + relative
        for index in range(u16(data, position + 12) + u16(data, position + 14)):
            entry = position + 16 + 8 * index
            name, target = u32(data, entry), u32(data, entry + 4)
            if name & 0x80000000:
                label = base + (name & 0x7fffffff)
                name = data[label + 2:label + 2 + u16(data, label) * 2].decode('utf-16le')
            key = (*parents, name)
            if target & 0x80000000: visit(target & 0x7fffffff, key)
            else:
                resource = base + target
                offset, size = file_offset(u32(data, resource)), u32(data, resource + 4)
                resources[key] = data[offset:offset + size]
    visit(0, ())
    return resources

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--exe', type=Path, default=Path('artifacts/publish/win-x64/Arca.exe'))
    parser.add_argument('--ico', type=Path, default=Path('src/AppPort.Desktop/Assets/Arca.ico'))
    parser.add_argument('--preview', type=Path)
    args = parser.parse_args()
    expected = {(width, height): hashlib.sha256(payload).hexdigest() for width, height, payload in icon_frames(args.ico)}
    resources = executable_resources(args.exe)
    groups = []
    for key, data in resources.items():
        if key[0] != 14: continue
        frames = {}
        for index in range(u16(data, 4)):
            position = 6 + index * 14
            width, height = data[position] or 256, data[position + 1] or 256
            resource_id = u16(data, position + 12)
            payload = resources.get((3, resource_id, key[2]))
            if payload is None: payload = next(value for ident, value in resources.items() if ident[:2] == (3, resource_id))
            frames[(width, height)] = hashlib.sha256(payload).hexdigest()
            if args.preview and width == 256 and payload.startswith(b'\x89PNG'):
                args.preview.parent.mkdir(parents=True, exist_ok=True)
                args.preview.write_bytes(payload)
        groups.append({'resource': list(key), 'dimensions': [f'{w}x{h}' for w, h in frames], 'matches_source': frames == expected})
    print(json.dumps({'executable': str(args.exe.resolve()), 'groups': groups}, ensure_ascii=False, indent=2))
    if not groups or not groups[0]['matches_source']: raise SystemExit('FAIL primary executable icon differs from source ICO')
    print(f'PASS primary executable icon: {len(expected)} frames match source ICO')

if __name__ == '__main__': main()
