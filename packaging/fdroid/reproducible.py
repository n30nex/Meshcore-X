"""Normalize only freshly generated, unsigned Android build outputs."""
import hashlib
from pathlib import Path
import struct
import sys
import zipfile


def require(condition, message):
    if not condition:
        raise ValueError(message)


def u32(data, offset):
    return struct.unpack_from("<I", data, offset)[0]


def designer(data):
    """Give the generated resource module a stable timestamp and content-based ID.

    The Android 36.1.2 task invokes Cecil with a deterministic MVID but the
    current time in the PE header. Run before compiling consumers and type maps.
    Only accept the expected unsigned, single-module resource designer.
    """
    pe = u32(data, 60)
    opt = pe + 24
    require(data[:2] == b"MZ" and data[pe:pe+4] == b"PE\0\0" and
            data[opt:opt+2] == b"\x0b\x01" and not u32(data, opt+128),
            "Expected unsigned PE32 designer")
    count, = struct.unpack_from("<H", data, pe+6)
    size, = struct.unpack_from("<H", data, pe+20)

    def position(rva):
        for i in range(count):
            base = opt + size + 40*i
            start, length, offset = struct.unpack_from("<III", data, base+12)
            if start <= rva < start + length:
                return offset + rva - start
        raise ValueError("Unexpected RVA in resource designer")

    header = position(u32(data, opt+96+14*8))
    signature, length = struct.unpack_from("<II", data, header+32)
    if length:
        at = position(signature)
        require(at + length <= len(data) and not any(data[at:at+length]),
                "Refusing signed designer")
    md = position(u32(data, header+8))
    require(data[md:md+4] == b"BSJB" and b"_Microsoft.Android.Resource.Designer\0" in data,
            "Unexpected designer identity")
    at = md + 16 + u32(data, md+12)
    streams, = struct.unpack_from("<H", data, at+2)
    at += 4
    heaps = {}
    for _ in range(streams):
        end = data.index(0, at+8, at+40)
        heaps[data[at+8:end]] = struct.unpack_from("<II", data, at)
        at = (end+4) & ~3
    require(b"#GUID" in heaps and heaps[b"#GUID"][1] == 16, "Expected exactly one designer MVID")
    guid = md + heaps[b"#GUID"][0]
    require(guid+16 <= len(data), "Short designer")
    fixed = bytearray(data)
    struct.pack_into("<I", fixed, pe+8, 0)
    fixed[guid:guid+16] = bytes(16)
    module_id = bytearray(hashlib.sha256(fixed).digest()[:16])
    module_id[7] = module_id[7] & 15 | 0x40
    module_id[8] = module_id[8] & 63 | 0x80
    fixed[guid:guid+16] = module_id
    return bytes(fixed)


def chunks(buf, start, end):
    while start < end:
        typ, header, size = struct.unpack_from("<HHI", buf, start)
        require(8 <= header <= size <= end-start, "Invalid resource chunk")
        yield typ, start, header, start+size
        start += size
    require(start == end, "Truncated table")


def resource_table(raw):
    """Sort aapt2's UTF-8 value pool, retaining every reference and style.

    Only handle the table format used by XCAN. New, styled, sparse or compact
    layouts require review. The build also compares aapt2 dumps before/after.
    """
    require(struct.unpack_from("<HHII", raw) == (2, 12, len(raw), 1), "Unexpected arsc header")
    pool, package = chunks(raw, 12, len(raw))
    kind, ptr, header, end = pool
    n, styles, flags, base, spans = struct.unpack_from("<5I", raw, ptr+8)
    require(kind == 1 and header == 28 and flags == 256 and not styles and not spans
            and base == header + 4*n and ptr+base < end and package[0] == 0x200,
            "Unsupported global string pool")
    offsets = [ptr+base+u32(raw, ptr+header+4*i) for i in range(n)]
    require(offsets == sorted(set(offsets)) and offsets[0] == ptr+base, "Aliased pool")
    strings = []
    for i, start in enumerate(offsets):
        pos = start
        for _ in range(2):
            length = raw[pos]
            pos += 1
            if length & 128:
                length = ((length & 127) << 8) | raw[pos]
                pos += 1
        stop = pos + length + 1
        limit = offsets[i+1] if i+1 < n else end
        require(stop <= limit and raw[stop-1] == 0 and not any(raw[stop:limit]), "Malformed string")
        strings.append(raw[start:stop])

    references = [[] for _ in strings]
    _, p, head, finish = package
    for kind, start, h, stop in chunks(raw, p+head, finish):
        if kind in (1, 0x202):
            continue  # package-local type/key pools and type specs
        require(kind == 0x201 and raw[start+9] == 0, "Unexpected Android resource type")
        entries, data = struct.unpack_from("<II", raw, start+12)
        require(start+h+4*entries == start+data <= stop, "Invalid resource offsets")
        for i in range(entries):
            off = u32(raw, start+h+4*i)
            if off == 0xffffffff:
                continue
            entry = start+data+off
            size, attrs = struct.unpack_from("<HH", raw, entry)
            require((size, attrs) in ((8, 0), (8, 4), (16, 1)), "Unexpected resource entry")
            if attrs & 1:
                count = u32(raw, entry+12)
                require(entry+16+12*count <= stop, "Bad resource map")
                values = range(entry+20, entry+20+12*count, 12)
            else:
                values = [entry+8]
            for val in values:
                require(val+8 <= stop and raw[val:val+3] == b"\x08\0\0", "Bad resource value")
                if raw[val+3] == 3:
                    references[u32(raw, val+4)].append(val+4)
    result = bytearray(raw)
    table = bytearray()
    for new, old in enumerate(sorted(range(n), key=lambda x: (strings[x], references[x]))):
        struct.pack_into("<I", result, ptr+header+4*new, len(table))
        table.extend(strings[old])
        for offset in references[old]:
            struct.pack_into("<I", result, offset, new)
    require(0 <= end-ptr-base-len(table) <= 3, "Unexpected value pool size")
    result[ptr+base:end] = table.ljust(end-ptr-base, b"\0")
    return bytes(result)


def normalize(source, output):
    with zipfile.ZipFile(source) as z:
        names = z.namelist()
        require(len(names) == len(set(names)) and "resources.arsc" in names, "Duplicate or missing entry")
        require(not any(n.upper().startswith("META-INF/") and
                        n.upper().endswith((".SF", ".RSA", ".DSA", ".EC")) for n in names),
                "Refusing signed APK")
        with Path(source).open("rb") as f:
            f.seek(z.start_dir-16)
            require(f.read(16) != b"APK Sig Block 42", "Refusing signed APK")
        with zipfile.ZipFile(output, "x") as target:
            for name in sorted(names):
                orig = z.getinfo(name)
                require(orig.compress_type in (0, 8) and not orig.is_dir(), "Unexpected ZIP entry")
                item = zipfile.ZipInfo(name, (1980, 1, 1, 0, 0, 0))
                item.create_system = 3
                item.external_attr = 0o100644 << 16
                data = z.read(orig)
                if name == "resources.arsc":
                    data = resource_table(data)
                target.writestr(item, data, compress_type=orig.compress_type, compresslevel=6)


if __name__ == "__main__":
    if sys.argv[1] == "designer" and len(sys.argv) == 3:
        path = Path(sys.argv[2]).resolve()
        require(path.name == "_Microsoft.Android.Resource.Designer.dll" and "obj" in path.parts,
                "Expected resource designer in the intermediate output directory")
        content = path.read_bytes()
        normalized = designer(content)
        if normalized != content:
            path.write_bytes(normalized)
        print("Verified deterministic generated Android resource module")
    elif sys.argv[1] == "apk" and len(sys.argv) == 4:
        normalize(Path(sys.argv[2]), Path(sys.argv[3]))
    else:
        raise SystemExit("Select designer or apk")
