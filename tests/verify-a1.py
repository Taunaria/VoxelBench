"""Recompute the A1 positions independently and check the published manifest."""
from hashlib import sha256
import json
from pathlib import Path
from struct import pack
import sys

if not __debug__:
    sys.exit("Run without -O to enable verification.")
root = Path(__file__).resolve().parents[1]
directory = Path(sys.argv[1])
raw = (directory / "manifest.json").read_bytes()
assert raw == (root / "experiments/adaptive/manifest.json").read_bytes()
assert (directory / "manifest.json.sha256").read_bytes() == (
    sha256(raw).hexdigest() + "  manifest.json\n").encode()
manifest = json.loads(raw)
assert manifest["Dataset"] == "A1" and manifest["Version"] == 1 and manifest["Seed"] == 1092
assert manifest["B01ManifestSha256"] == sha256((root / "reference/B01/manifest.json").read_bytes()).hexdigest()
assert manifest["Mask"]["Variants"] == ["Full", "Binary"]
assert manifest["Materials"]["Variants"] == ["Full", "Flex"]
assert len(manifest["Cases"]) == 33
cases = iter(manifest["Cases"])
names = {"manifest.json", "manifest.json.sha256"}
cells = 0
for edge in (8, 16, 32):
    volume = edge ** 3
    order = sorted(range(volume), key=lambda j: sha256(pack("<III", 1092, edge, j)).digest())
    for target in (0, 1, 5, 10, 25, 50, 75, 90, 95, 99, 100):
        case = next(cases)
        count = round(volume * target / 100)
        assert case["Id"] == f"{edge}-{target:03d}"
        assert (case["Edge"], case["TargetPercent"], case["Cells"]) == (edge, target, volume)
        assert (case["Occupied"], case["Empty"]) == (count, volume - count)
        assert case["ActualPercent"] == 100 * count / volume
        selected = set(order[:count])
        mask = bytes(j in selected for j in range(volume))
        for field, kind, expected in (("Mask", "bool", mask),
                                      ("Materials", "uint32", pack(f"<{volume}I", *mask))):
            name = f"{edge}-{target:03d}.{kind}.bin"
            assert case[field] == {"Type": kind, "Path": name, "Bytes": len(expected),
                                   "Sha256": sha256(expected).hexdigest()}, name
            assert (directory / name).read_bytes() == expected, name
            names.add(name)
            cells += volume
assert {p.name for p in directory.iterdir()} == names
print(f"A1 OK: 33 cases, {len(names)-2} inputs, {cells} cell values")
