"""v2 design invariants, no performance data."""
import sys
from pathlib import Path
from unittest import TestCase
sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'tools'))
from measurement_plan import PLAN, family_interval, primary, validate_batch

test = TestCase()
for size in (12, 24):
    loads = [.1]*size
    for label in ('d3', 'va2'):
        groups = {}
        for op, a, b in PLAN[label]:
            for world in PLAN['strata'][op]:
                for edge in PLAN['edges']:
                    key = (world, None if op == 'density-trace' else 0, edge, op) if label == 'd3' else (world, edge, op)
                    groups.setdefault(key, {}).update({a: [100]*size, b: [200]*size})
        pairs = primary(label, groups, loads)
        test.assertEqual(len(pairs), 5 if label == 'd3' else 4)
        for pair in pairs:
            test.assertAlmostEqual(pair['stats']['ratio']['p50'], .5)
            test.assertEqual(pair['decision'], 'faster')
        first = next(iter(groups))
        groups[first][PLAN[label][0][1]] = [20, 2000]*(size//2)
        test.assertEqual(primary(label, groups, loads)[0]['decision'], 'unusable')
        del groups[first]
        test.assertRaises(KeyError, primary, label, groups, loads)
test.assertEqual(family_interval(range(12)), [0,11])
test.assertEqual(family_interval(range(24)), [4,19])
# Same extremes, same margin. Only the predeclared number of pairs changes.
for size, expected in [(12, [.94, 1.06]), (24, [1., 1.])]:
    test.assertEqual(family_interval([.94, 1.06] + [1.]*(size-2)), expected)
test.assertRaises(ValueError, family_interval, range(8))
sample = dict(Operation='Repair', Batch=1024, Ticks=[2050, 4000])
validate_batch(sample, 'B1-1-2', 10**9, 41)
for bad in (dict(Batch=1), dict(Ticks=[2000]), dict(Ticks=[0])):
    test.assertRaises(ValueError, validate_batch, sample | bad, 'B1-1-2', 10**9, 41)
print('v2 plan, both looks, pairing, missing cases and clock floors verified')
