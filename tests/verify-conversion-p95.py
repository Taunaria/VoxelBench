"""Independently recompute the preregistered single-conversion percentiles."""
import hashlib
import json
import math
from datetime import datetime
from pathlib import Path
import statistics
import sys

path = Path(sys.argv[1])
diagnostic = sys.argv[2:] == ['--diagnostic']
if sys.argv[2:] and not diagnostic:
    raise SystemExit('usage: verify-conversion-p95.py <archive> [--diagnostic]')
plan = json.loads((path / 'plan.json').read_text())
context = json.loads((path / 'context.json').read_text())
rows = json.loads((path / 'summary.json').read_text())
control = json.loads((path / 'control.json').read_text())
status = json.loads((Path(control['path']) / 'status.json').read_text())
fixture_path = Path(__file__).resolve().parents[1] / 'datasets/d1-1.1.json'
dll_path = Path(__file__).resolve().parents[1] / 'artifacts/bin/VoxelBench/release/VoxelBench.dll'
fixture_raw = fixture_path.read_bytes()
fixture = json.loads(fixture_raw)
expected = {(name, phase, edge, variant): (state['n'], state['sha256'])
            for name in ('compact', 'scatter', 'density')
            for phase, state in enumerate(fixture['field']['series'][name]['phases']) if state['n'] >= 48
            for edge in (16, 32, 64) for variant in range(4)}
if (plan != context['plan'] or plan['operation'] not in ('convert-full', 'range64x64')
        or plan['processes'] != 100 or plan['maxMainBlocks'] != 1
        or plan['batch'] != 1 or plan['selectedSample'] != 0 or len(context['runs']) != 100
        or (not diagnostic and (status['status'] not in ('reliable', 'limited') or status['valid'] != 100))
        or (diagnostic and (status['status'] != 'failed' or status['valid'] != 0))
        or status['retry'] or len(rows) != 108 or hashlib.sha256(fixture_raw).hexdigest() != plan['fixtureSha256']
        or hashlib.sha256(dll_path.read_bytes()).hexdigest() != plan['dllSha256']
        or {(r['scenario'], r['phase'], r['edge'], r['variant']) for r in rows} != expected.keys()):
    raise SystemExit('invalid plan, budget, or unconfirmed quality')
if plan.get('previousCalibration', 0) == 4:
    previous = Path(__file__).resolve().parents[1] / 'artifacts/measurement-control/d3-range-p95-2e1f78ffd51e43598eb494a575b8b550/status.json'
    old = json.loads(previous.read_text())
    if (plan['operation'] != 'range64x64' or plan['maxCalibration'] != 5
            or (old['status'], old['started'], old['valid'], old['rejected']) != ('failed', 4, 0, 4)
            or status['started'] - 100 > 5):
        raise SystemExit('invalid remaining calibration budget')
runs = []
pids = set()
for i, item in enumerate(context['runs'], 1):
    raw = (path / f'{i}.json').read_bytes()
    if hashlib.sha256(raw).hexdigest() != item['sha256'] or item['ordinal'] != i:
        raise SystemExit('raw file hash or ordinal mismatch')
    run = json.loads(raw)
    if (run['ProcessId'] in pids or run['ProcessId'] != item['pid'] or run['Series'] != (i - 1) % 24 + 1
            or run['FixtureSha256'] != plan['fixtureSha256'] or run['LayoutWarmups'] != 12
            or (runs and datetime.fromisoformat(run['Started']) < datetime.fromisoformat(runs[-1]['Finished']))):
        raise SystemExit('reused process')
    pids.add(run['ProcessId'])
    runs.append(run)
for row in rows:
    key = row['scenario'], row['phase'], row['edge'], row['variant']
    values = []
    for run in runs:
        cases = [c for c in run['Cases'] if (c['Scenario'], c['Phase'], c['Edge'], c['Variant']) == key]
        if len(cases) != 1 or (cases[0]['Count'], cases[0]['Hash']) != expected[key]:
            raise SystemExit('missing or duplicate case')
        samples = [s for s in cases[0]['Samples'] if s['Operation'] == plan['operation']]
        if (len(samples) != 1 or samples[0]['Batch'] != 1 or samples[0]['Ticks'] < 50 * run['ClockStepTicks']
                or samples[0]['Ticks'] * 1e9 / run['TimestampFrequency'] < 2000
                or run['TimerOverheadP95Ticks'] > samples[0]['Ticks'] * .05):
            raise SystemExit('invalid single sample')
        values.append(samples[0]['Ticks'] * 1e9 / run['TimestampFrequency'])
    if (row['n'] != 100 or row['values_ns'] != values
            or not math.isclose(row['p50_ns'], statistics.median(values))
            or not math.isclose(row['p95_ns'], sorted(values)[94])):
        raise SystemExit('percentile mismatch')
print('108 single-operation rows independently recomputed; 100 processes; ' +
      ('REJECTED, no performance claim' if diagnostic else 'confirmed quality'))
