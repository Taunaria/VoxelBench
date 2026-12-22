"""Independently check the A2 layouts and counts against a verified A1 directory."""
from collections import Counter
from functools import cache
from hashlib import sha256
from itertools import product
import json
from pathlib import Path
from struct import pack, unpack
import sys

if not __debug__:
    sys.exit("Run without -O to enable verification.")


@cache
def orders(n):
    # Construct octants recursively, without sorting on a computed rank.
    if n == 1:
        return [0], [0]
    half = n // 2
    compact, scattered = orders(half)

    def place(index, octant):
        x = index % half + (octant >> 2) * half
        y = index // half % half + ((octant >> 1) & 1) * half
        z = index // (half * half) + (octant & 1) * half
        return x + n * y + n * n * z

    return ([place(i, o) for o in range(8) for i in compact],
            [place(i, o) for i in scattered for o in (0, 7, 3, 4, 5, 2, 6, 1)])


def check_structure(n, mask, values, stats):
    for axis, stride in zip("XYZ", (1, n, n * n)):
        boundaries = changes = 0
        for j in range(len(values)):
            if (j // stride) % n:
                boundaries += mask[j] != mask[j - stride]
                changes += values[j] != values[j - stride]
        assert stats["Pairs"][axis] == n * n * (n - 1)
        assert stats["MaskChanges"][axis] == boundaries
        assert stats["ValueChanges"][axis] == changes
        assert stats["MaterialChanges"][axis] == changes - boundaries
    for field in ("Pairs", "MaskChanges", "ValueChanges", "MaterialChanges"):
        assert stats[field]["Total"] == sum(stats[field][axis] for axis in "XYZ")

    # Merge each group of eight children into its parent, tracking min/max values.
    low = high = values
    levels = []
    size = 1
    while n > 1:
        size *= 2
        offsets = [x + n * y + n * n * z for x, y, z in product(range(2), repeat=3)]
        bases = [2 * (x + n * y + n * n * z)
                 for z, y, x in product(range(n // 2), repeat=3)]
        low = [min(low[b + k] for k in offsets) for b in bases]
        high = [max(high[b + k] for k in offsets) for b in bases]
        levels.append(dict(Edge=size, Blocks=len(bases), Empty=high.count(0),
                           HomogeneousMask=high.count(0) + len(low) - low.count(0),
                           HomogeneousValues=sum(a == b for a, b in zip(low, high))))
        n //= 2
    assert stats["Levels"] == levels


source, output = map(Path, sys.argv[1:])
raw = (output / "manifest.json").read_bytes()
assert (output / "manifest.json.sha256").read_bytes() == (sha256(raw).hexdigest() + "  manifest.json\n").encode()
data = json.loads(raw)
a1 = (source / "manifest.json").read_bytes()
assert data["Dataset"] == "A2" and data["Version"] == 1
assert data["A1ManifestSha256"] == sha256(a1).hexdigest()
assert data["Mask"]["Variants"] == ["Full", "Binary"]
assert data["Materials"]["Variants"] == ["Full", "Flex"]
assert len(data["Cases"]) == len(json.loads(a1)["Cases"]) == 33
files = {"manifest.json", "manifest.json.sha256"}
cells = variants = 0
for row, original in zip(data["Cases"] + [data["MaterialControl"]], json.loads(a1)["Cases"] + [None]):
    n = row["Edge"]
    volume = n ** 3
    k = row["Occupied"]
    assert row["MaskCheckerboardApplicable"] == (2 * k == volume)
    compact, scattered = orders(n)
    layouts = {"Compact": compact}
    if original:
        assert row["SourceId"] == original["Id"] and row["TargetPercent"] == original["TargetPercent"]
        assert k == original["Occupied"] and n == original["Edge"]
        reference = unpack(f"<{volume}I", (source / original["Materials"]["Path"]).read_bytes())
        layouts.update(Layers=range(volume), Scattered=scattered, Random=None)
    else:
        assert n == 8 and k == 512 and row["SourceId"] == "control-8"
        reference = [1] * 256 + [0x01000001] * 256
    if not original or 2 * k == volume:
        layouts["Checkerboard"] = sorted(range(volume), key=lambda j: (j ^ (j // n) ^ (j // (n*n))) & 1)
    histogram = Counter(reference)
    assert row["Histogram"] == {str(v): count for v, count in histogram.items()}
    seen = set()
    for variant in row["Variants"]:
        pattern = variant["Pattern"]
        values = [0] * volume
        order = layouts[pattern]
        if order is None:
            values = list(reference)
        else:
            for j, v in zip(order, filter(bool, reference)):
                values[j] = v
        assert Counter(values) == histogram
        mask = bytes(bool(v) for v in values)
        for field, kind, expected in (("Mask", "bool", mask), ("Materials", "uint32", pack(f"<{volume}I", *values))):
            name = f"{row['SourceId']}-{pattern}.{kind}.bin"
            assert variant[field] == dict(Type=kind, Path=name, Bytes=len(expected), Sha256=sha256(expected).hexdigest())
            assert (output / name).read_bytes() == expected, name
            files.add(name)
        assert variant["Aliases"] == (["Layers", "Scattered", "Random"] if original and k in (0, volume) else [])
        assert pattern not in seen
        seen.update([pattern, *variant["Aliases"]])
        check_structure(n, mask, values, variant["Structure"])
        variants += 1
        cells += volume
    assert seen == set(layouts)
assert variants == 119 and {p.name for p in output.iterdir()} == files
print(f"A2 OK: 117 variants + 2 controls, {len(files)-2} inputs, {cells} positions per type")
