"""Read-only tModLoader .tmod archive reader and Workshop dependency resolver."""
import hashlib
import re
import struct
import zlib
from pathlib import Path

_LIST_TAGS = {
    'dllReferences', 'modReferences', 'weakReferences',
    'sortAfter', 'sortBefore', 'buildIgnores'
}
_FLAG_TAGS = {
    'noCompile', 'hideCode', '!hideCode', 'hideResources', '!hideResources',
    'includeSource', '!includeSource', 'playableOnPreview', '!playableOnPreview',
    'translationMod'
}
_BYTE_TAGS = {'side'}
_SIDES = {0: 'Both', 1: 'Client', 2: 'Server', 3: 'NoSync'}


def _read_7bit_str(buf, pos):
    length = shift = 0
    while True:
        b = buf[pos]
        pos += 1
        length |= (b & 0x7F) << shift
        if not (b & 0x80):
            break
        shift += 7
    return buf[pos:pos + length].decode('utf8', errors='replace'), pos + length


def _ver_tuple(text):
    nums = [int(x) for x in re.findall(r'\d+', text or '')]
    return tuple(nums) if nums else (0,)


def _parse_ref_name(entry):
    # modReferences entries may look like "Luminance@1.0.14" or "SerousCommonLib".
    return entry.split('@', 1)[0].strip()


def _parse_tmod_header(data):
    if len(data) < 285 or data[:4] != b'TMOD':
        raise ValueError('Not a valid .tmod archive')
    pos = 4
    tml_ver, pos = _read_7bit_str(data, pos)
    pos += 20 + 256 + 4  # sha1 + signature + dataLen
    mod_name, pos = _read_7bit_str(data, pos)
    mod_ver, pos = _read_7bit_str(data, pos)
    count, = struct.unpack_from('<i', data, pos)
    pos += 4
    entries = []
    for _ in range(count):
        fname, pos = _read_7bit_str(data, pos)
        ulen, clen = struct.unpack_from('<ii', data, pos)
        pos += 8
        entries.append((fname, ulen, clen))
    return mod_name, mod_ver, tml_ver, entries, pos


def read_tmod_entry(path, target_name):
    data = Path(path).read_bytes()
    _, _, _, entries, off = _parse_tmod_header(data)
    for fname, ulen, clen in entries:
        raw = data[off:off + clen]
        off += clen
        if fname == target_name:
            return zlib.decompress(raw, -15) if clen != ulen else raw
    return None


def read_tmod_meta(path):
    path = Path(path)
    data = path.read_bytes()
    mod_name, mod_ver, tml_ver, entries, off = _parse_tmod_header(data)
    info = {}
    for fname, ulen, clen in entries:
        raw = data[off:off + clen]
        off += clen
        if fname == 'Info':
            buf = zlib.decompress(raw, -15) if clen != ulen else raw
            q = 0
            while q < len(buf):
                tag, q = _read_7bit_str(buf, q)
                if not tag:
                    break
                if tag in _LIST_TAGS:
                    vals = []
                    while q < len(buf):
                        v, q = _read_7bit_str(buf, q)
                        if not v:
                            break
                        vals.append(v)
                    info[tag] = vals
                elif tag in _FLAG_TAGS:
                    info[tag] = True
                elif tag in _BYTE_TAGS:
                    info[tag] = _SIDES.get(buf[q], str(buf[q]))
                    q += 1
                else:
                    v, q = _read_7bit_str(buf, q)
                    info[tag] = v
            break
    mod_refs = [_parse_ref_name(r) for r in info.get('modReferences', []) if _parse_ref_name(r)]
    weak_refs = [_parse_ref_name(r) for r in info.get('weakReferences', []) if _parse_ref_name(r)]
    return dict(
        name=mod_name,
        version=mod_ver,
        tmlVersion=tml_ver,
        displayName=info.get('displayName', mod_name),
        side=info.get('side', 'Both'),
        modReferences=mod_refs,
        weakReferences=weak_refs,
        dllReferences=info.get('dllReferences', []),
        files=[e[0] for e in entries],
        path=str(path),
    )


def default_mod_roots(tml, repo_root):
    tml = Path(tml).resolve()
    roots = []
    local_mods = Path(repo_root) / '.local/tModLoader/Mods'
    if local_mods.is_dir():
        roots.append(local_mods)
    workshop = tml.parent.parent / 'workshop/content/1281930'
    if workshop.is_dir():
        roots.append(workshop)
    return roots


def _compatible_tml(tml_ver, max_tml_ver=None):
    vt = _ver_tuple(tml_ver)
    # Skip legacy 1.4.3 LTS stream (<= 2022.x) and versions newer than installed tML.
    if vt < (2023, 0):
        return False
    if max_tml_ver and vt > _ver_tuple(max_tml_ver):
        return False
    return True


def discover_mods(roots, max_tml_ver=None):
    """Scan .tmod files across roots and pick the best compatible version per mod name."""
    best = {}
    for root in roots:
        root = Path(root)
        if not root.is_dir():
            continue
        for tmod in root.rglob('*.tmod'):
            try:
                meta = read_tmod_meta(tmod)
            except (OSError, ValueError, struct.error, zlib.error):
                continue
            if not _compatible_tml(meta['tmlVersion'], max_tml_ver):
                continue
            key = meta['name'].lower()
            rank = (_ver_tuple(meta['tmlVersion']), _ver_tuple(meta['version']))
            prev = best.get(key)
            if prev is None or rank > prev[0]:
                best[key] = (rank, meta)
    return {k: v[1] for k, v in best.items()}


def resolve_extra_mods(names, tml, repo_root, mod_roots=None, max_tml_ver='2026.10.3.1', skip_mod='TerrariaPlayerAgent'):
    requested = [n.strip() for n in names if n and n.strip()]
    if not requested:
        return []
    roots = default_mod_roots(tml, repo_root) if mod_roots is None else list(mod_roots)
    available = discover_mods(roots, max_tml_ver=max_tml_ver)
    resolved = []
    seen = {skip_mod.lower()}

    def visit(name, auto_dep):
        key = name.lower()
        if key in seen:
            return
        meta = available.get(key)
        if not meta:
            searched = ', '.join(str(r) for r in roots) or '(none)'
            raise FileNotFoundError(f"Extra mod '{name}' not found in {searched}")
        seen.add(key)
        for dep in meta['modReferences']:
            visit(dep, True)
        sha = hashlib.sha256(Path(meta['path']).read_bytes()).hexdigest()
        resolved.append(dict(
            name=meta['name'],
            version=meta['version'],
            tmlVersion=meta['tmlVersion'],
            side=meta['side'],
            path=meta['path'],
            sha256=sha,
            autoDep=auto_dep,
            modReferences=meta['modReferences'],
        ))

    for name in requested:
        visit(name, False)
    return resolved
