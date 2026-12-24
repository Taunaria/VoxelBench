"""Frozen v2 design. Aggregate within process, pair within cycle, infer across processes."""
from hashlib import sha256
import json
import math
from pathlib import Path
from statistics import geometric_mean

from measurement_quality import describe

SOURCE = Path(__file__).with_name('measurement-plan-v2.json')
RAW = SOURCE.read_bytes()
PLAN = json.loads(RAW)
DIGEST = sha256(RAW).hexdigest()


def batch_size(operation, name):
    value = PLAN['batch'][operation]
    if operation != 'Load':
        return value
    return value['B1' if name.startswith('B1-') else 'empty' if name.endswith('-0')
                 else '48' if name in ('Block48', 'Spread48') else 'other']


def validate_batch(sample, name, frequency, step):
    batch = batch_size(sample['Operation'], name)
    ticks = sample['Ticks']
    if (type(step) is not int or step <= 0 or frequency <= 0 or sample['Batch'] != batch
            or min(ticks if isinstance(ticks, list) else [ticks]) <
            max(step * PLAN['clockSteps'], frequency * PLAN['minNs'] / 1e9)):
        raise ValueError(f'v2 clock floor or batch mismatch {name} {sample["Operation"]}')


def family_interval(values):
    # Exact sign interval. Bonferroni covers all planned ratios and both looks.
    n = len(values)
    tests = (len(PLAN['d3']) + len(PLAN['va2'])) * PLAN['maxBlocks']
    k, tail = 0, 0
    while k < n//2 and 2 * tests * (tail + math.comb(n, k)) <= PLAN['familyAlpha'] * 2**n:
        tail += math.comb(n, k)
        k += 1
    if not k:
        raise ValueError('insufficient independent processes')
    ordered = sorted(values)
    return [ordered[k-1], ordered[-k]]


def primary(label, groups, loads):
    if (len(loads) not in (12, 24) or label not in ('d3', 'va2') or SOURCE.read_bytes() != RAW):
        raise ValueError('unexpected plan or sample count')
    comparisons = []
    for op, candidate, reference in PLAN[label]:
        keys = []
        for name in PLAN['strata'][op]:
            for edge in PLAN['edges']:
                if label == 'd3':
                    keys.append((name, None if op == 'density-trace' else 0, edge, op))
                else:
                    keys.append((name, edge, op))

        def aggregate(variant):
            rows = [groups[k][variant] for k in keys]
            if any(len(row) != len(loads) or min(row) <= 0 for row in rows):
                raise ValueError('missing or unresolved primary input')
            return [geometric_mean(column) for column in zip(*rows, strict=True)]

        a, b = aggregate(candidate), aggregate(reference)
        ratios = [x/y for x, y in zip(a, b, strict=True)]
        stats = {k: describe(v, loads) for k, v in [('candidate', a), ('reference', b), ('ratio', ratios)]}
        flags = [k+'-'+flag for k, s in stats.items() for flag in s['flags']]
        lo, hi = family_interval(ratios)
        relative = (hi-lo)/(2*stats['ratio']['p50'])
        if relative > PLAN['maxRelativeHalfWidth']:
            flags.append('precision')
        delta = PLAN['practicalMargin']
        decision = ('unusable' if flags else 'faster' if hi < 1-delta else 'slower' if lo > 1+delta
                    else 'equivalent' if lo >= 1-delta and hi <= 1+delta else 'inconclusive')
        comparisons.append(dict(operation=op, alternative=candidate, baseline=reference, keys=keys,
                                stats=stats, ratios=ratios, familyCI95=[lo, hi], relativeHalfWidth=relative,
                                decision=decision, flags=flags))
    return comparisons
