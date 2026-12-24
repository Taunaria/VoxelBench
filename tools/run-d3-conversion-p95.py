#!/usr/bin/env python3
"""Predeclared single-conversion tail experiment, 100 independent processes."""
from datetime import datetime
import hashlib
import json
import math
import os
from pathlib import Path
import platform
import re
import statistics
import subprocess
import sys
import uuid

from measurement_guard import controlled

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / 'artifacts/bin/VoxelBench/release/VoxelBench.dll'
FIXTURE = ROOT / 'datasets/d1-1.1.json'
FIXTURE_HASH = '5a559e70b32f78ef0b8965559672f4effdace8dbd1a236729d5d3e236f2ef804'
COUNT = 100


def sha(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def main():
    if sys.argv[1:] not in ([], ['--range'], ['--range-remaining']) or platform.system() != 'Darwin' or sha(FIXTURE) != FIXTURE_HASH:
        raise SystemExit('requires macOS, the fixed D1 fixture, and optional --range or --range-remaining')
    remaining = sys.argv[1:] == ['--range-remaining']
    is_range = bool(sys.argv[1:])
    if remaining:
        previous = ROOT / 'artifacts/measurement-control/d3-range-p95-2e1f78ffd51e43598eb494a575b8b550/status.json'
        status = json.loads(previous.read_bytes())
        if (status['status'], status['started'], status['valid'], status['rejected']) != ('failed', 4, 0, 4):
            raise SystemExit('previous range budget is not the documented four rejected starts')
        if sha(DLL) != '0015a939ae6a224a0c848281d6398ce164cab857d50dc61e8aa360c4362f05df':
            raise SystemExit('range continuation requires the original measurement build')
    operation = 'range64x64' if is_range else 'convert-full'
    label = 'd3-range-p95' if is_range else 'd3-conversion-p95'
    output = ROOT / 'artifacts' / label / uuid.uuid4().hex
    output.mkdir(parents=True)
    print(output, flush=True)
    dll_hash = sha(DLL)
    fixture = json.loads(FIXTURE.read_bytes())
    expected = {(name, phase, edge, variant): (state['n'], state['sha256'])
                for name in ('compact', 'scatter', 'density')
                for phase, state in enumerate(fixture['field']['series'][name]['phases']) if state['n'] >= 48
                for edge in (16, 32, 64) for variant in range(4)}
    runs, contexts = [], []
    plan = dict(operation=operation, batch=1, selectedSample=0, processes=COUNT,
                maxMainBlocks=1, maxCalibration=5 if remaining else 9, previousCalibration=4 if remaining else 0,
                fixtureSha256=FIXTURE_HASH,
                dllSha256=dll_hash, minimumClockSteps=50, minimumNs=2000,
                maximumEmptyOverheadFraction=.05, method='nearest-rank p95 of 100 independent single operations',
                note='instrumented end-to-end single operation, includes measurement overhead')
    (output / 'plan.json').write_text(json.dumps(plan, indent=2) + '\n')

    def run(calibration, ordinal):
        directory = output / 'calibration' if calibration else output
        directory.mkdir(exist_ok=True)
        if not calibration and ordinal == 1:
            runs.clear(); contexts.clear()
        if sha(DLL) != dll_hash or sha(FIXTURE) != FIXTURE_HASH:
            raise ValueError('measurement inputs changed')
        series = (ordinal - 1) % 24 + 1
        cmd = ['/usr/bin/time', '-l', 'dotnet', str(DLL), 'd3-range-probe' if is_range else 'd3-probe', str(FIXTURE), '1', str(series)]
        proc = subprocess.run(cmd, capture_output=True, env=dict(os.environ, DOTNET_TieredCompilation='0'))
        (directory / f'{ordinal}.json').write_bytes(proc.stdout)
        (directory / f'{ordinal}.stderr.txt').write_bytes(proc.stderr)
        match = re.search(rb'^\s*(\d+)\s+maximum resident set size', proc.stderr, re.MULTILINE)
        if proc.returncode or not match:
            raise ValueError('probe or peak-RSS capture failed')
        item = json.loads(proc.stdout)
        start, end = datetime.fromisoformat(item['Started']), datetime.fromisoformat(item['Finished'])
        if (item['Series'] != series or item['FixtureSha256'] != FIXTURE_HASH or len(item['Cases']) != len(expected)
                or item['ProcessId'] <= 0 or item['TimestampFrequency'] <= 0 or item['ClockStepTicks'] <= 0
                or item['LayoutWarmups'] != 12 or item['Calibration']['Allocated'] != 64 * 4120
                or item['Calibration']['Held'] != item['Calibration']['Allocated'] or end < start
                or any(x['ProcessId'] == item['ProcessId'] for x in runs)
                or (runs and start < datetime.fromisoformat(runs[-1]['Finished']))
                or (runs and any(item[k] != runs[0][k] for k in ('Runtime', 'Os', 'ProcessorCount', 'TimestampFrequency')))):
            raise ValueError('invalid or overlapping process')
        found = set()
        order = {}
        for case in item['Cases']:
            key = (case['Scenario'], case['Phase'], case['Edge'], case['Variant'])
            order.setdefault(key[:3], []).append(case['Variant'])
            samples = [s for s in case['Samples'] if s['Operation'] == operation]
            if (key in found or key not in expected or (case['Count'], case['Hash']) != expected[key]
                    or len(samples) != 1 or samples[0]['Batch'] != 1):
                raise ValueError('invalid D1 state or conversion sample')
            t = samples[0]['Ticks']
            if (t <= 0 or t < 50 * item['ClockStepTicks'] or t * 1e9 / item['TimestampFrequency'] < 2000
                    or item['TimerOverheadP95Ticks'] < 0 or item['TimerOverheadP95Ticks'] > t * .05):
                raise ValueError('single-conversion resolution or overhead insufficient')
            found.add(key)
        if found != expected.keys():
            raise ValueError('incomplete conversion matrix')
        if any(seq != [(i + series - 1) % 4 for i in range(4)] for seq in order.values()):
            raise ValueError('unbalanced format order')
        contexts.append(dict(ordinal=ordinal, series=series, pid=item['ProcessId'], peakRss=int(match[1]),
                             sha256=sha(directory / f'{ordinal}.json')))
        (directory / 'context.json').write_text(json.dumps(dict(plan=plan, runs=contexts), indent=2) + '\n')
        if not calibration:
            runs.append(item)
        return (end-start).total_seconds()

    def summarize():
        if len(runs) != COUNT:
            raise ValueError('incomplete independent-process budget')
        rows, groups = [], {}
        for key in sorted(expected):
            scenario, phase, edge, variant = key
            vals = []
            for item in runs:
                case = next(c for c in item['Cases'] if (c['Scenario'], c['Phase'], c['Edge'], c['Variant']) == key)
                sample = next(s for s in case['Samples'] if s['Operation'] == operation)
                vals.append(sample['Ticks'] * 1e9 / item['TimestampFrequency'])
            ordered = sorted(vals)
            rows.append(dict(scenario=scenario, phase=phase, edge=edge, variant=variant, n=len(vals),
                             p50_ns=statistics.median(vals), p95_ns=ordered[math.ceil(.95 * len(vals))-1],
                             values_ns=vals))
            groups.setdefault((scenario, phase, edge, operation), {})[variant] = vals
        (output / 'summary.json').write_text(json.dumps(rows, indent=2) + '\n')
        print('single-operation p95', operation, len(rows), 'rows', flush=True)
        return groups

    controlled(ROOT, label, run, summarize, COUNT, output, max_blocks=1,
               max_calibration_attempts=1 if remaining else 2)


if __name__ == '__main__':
    main()
