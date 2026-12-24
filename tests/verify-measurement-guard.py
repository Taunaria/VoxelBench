"""Reproducible v1 integration with synthetic process values, never benchmark evidence."""
import contextlib
import fcntl
import io
import json
import os
from pathlib import Path
import sys
import tempfile
import uuid
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]/'tools'))
import measurement_guard as guard
from measurement_quality import describe, evaluate


def exercise(root, size, mode='full', change=None, fail=None, planned=False):
    run, phase = str(uuid.uuid4()), str(uuid.uuid4())
    grant = root/f'resource-{run}.{phase}.contract.json'
    report = root/f'resource-{run}.{phase}.report.json'
    env = dict(CTF_MEASUREMENT_CONTRACT=str(grant), CTF_MEASUREMENT_REPORT=str(report))
    t = guard.now()
    g = dict(version=1, reservationId=run, phaseId=phase, resourceClass='exclusive', sampledAt=t,
             grantedAt=t, expiresAt=t+15000, stage=3, observed=True, events=[], disturbed=False,
             mode=mode, capacity=dict(cores=10, background=.225, available=7, median=.2, p90=.4,
                                      thermal='normal', pressure='normal'))
    g.update(change or {})
    guard.publish(grant, g)
    if mode == 'local':
        env = {}
    if fail == 'partial':
        env.pop('CTF_MEASUREMENT_REPORT')
    calls, measurements = [], []
    def probe(cal, i):
        if not cal:
            measurements.append(i)
        calls.append(i)
        if fail == 'lost':
            guard.publish(grant, dict(g, observed=False))
        if fail == 'child':
            raise SystemExit(42)
        return 2 if fail == 'noisy' and i % 2 else 1

    def summarize():
        seq = [1, 2] if fail == 'series' else [1, 1]
        if planned:
            groups = {}
            for op, _, _ in guard.PLAN['d3']:
                for name in guard.PLAN['strata'][op]:
                    for edge in guard.PLAN['edges']:
                        key = (name, None if op == 'density-trace' else 0, edge, op)
                        groups[key] = {v: seq*(len(measurements)//2) for v in range(4)}
            return groups
        return {('world', k): {v: seq*(len(measurements)//2) for v in range(k)} for k in ([4, 3] if size == 12 else [4])}

    def sleep(_):
        if mode == 'calibration' and report.exists() and json.loads(report.read_bytes())['status'] == 'calibrated':
            guard.publish(grant, dict(g, mode='limited'))

    code = 0
    with patch.dict(os.environ, env, clear=True), patch.object(guard.tempfile, 'gettempdir', return_value=str(root)), \
         patch.object(guard.time, 'sleep', sleep), patch.object(guard, 'local_sample', return_value=dict(
             background=.225, cores=10, critical=False)) as local, contextlib.redirect_stdout(io.StringIO()):
        try:
            if planned:
                guard.controlled(root, 'd3', probe, summarize, size, design='d3', two_blocks=True)
            else:
                guard.controlled(root, 'test', probe, summarize, size)
        except SystemExit as exc:
            code = exc.code
        assert local.called == (mode == 'local')
    return code, len(calls), json.loads(report.read_bytes()) if report.exists() else {}


with tempfile.TemporaryDirectory() as name:
    root = Path(name)
    code, calls, status = exercise(root, 12, planned=True)
    assert (code, calls, status['valid']) == (0, 29, 24)
    assert exercise(root, 12, planned=True, fail='series')[:2] == (75, 29)
    assert exercise(root, 12, planned=True, mode='limited')[:2] == (75, 5)
    assert exercise(root, 12, planned=True, fail='lost')[:2] == (75, 1)
    for n in (8, 12):
        assert exercise(root, n, 'local')[:2] == (0, n+5)
        code, count, m = exercise(root, n)
        assert not code and count == n+5 and m['valid'] == n and m['rejected'] == 5 and m['status'] == 'reliable'
        assert exercise(root, n, 'calibration')[2]['status'] == 'limited'
        assert exercise(root, n, fail='series')[:2] == (75, 5+2*n)
        assert exercise(root, n, 'limited', fail='series')[:2] == (75, 5+n)
        assert exercise(root, n, fail='noisy')[:2] == (75, 9)
        assert exercise(root, n, fail='lost')[:2] == (75, 1)
        assert exercise(root, n, fail='child')[:2] == (42, 1)
        assert exercise(root, n, fail='partial')[:2] == (75, 0)
        for change in (dict(version=2), dict(phaseId=str(uuid.uuid4())), dict(reservationId=str(uuid.uuid4())),
                       dict(expiresAt=guard.now()-1), dict(events=['pressure']), dict(disturbed=True)):
            assert exercise(root, n, change=change)[:2] == (75, 0)
        with (root/'voxelbench-mac-measure.lock').open('a') as lock:
            fcntl.flock(lock, fcntl.LOCK_EX)
            assert exercise(root, n)[:2] == (75, 0)
    if len(sys.argv) == 2:
        trace = [json.loads(line) for line in Path(sys.argv[1]).read_text().splitlines()]
        for _, processes in trace:
            fraction = min(1., sum(cpu for name, cpu in processes)/1000)
            capacity = dict(cores=10, available=10*(1-fraction), background=fraction, median=fraction,
                            p90=fraction, thermal=None, pressure=None)
            assert exercise(root, 8, change=dict(capacity=capacity))[0] == 0
        print(len(trace), 'granted #4013 snapshots replayed, no second admission')

with patch.object(os, 'getpid', return_value=100), patch.object(os, 'cpu_count', return_value=10), \
     patch.object(guard.subprocess, 'check_output', return_value='100 99 1\n102 101 225\n101 100 120\n99 1 40\n97 1 100'), \
     patch.object(guard.subprocess, 'run') as check:
    check.return_value.stdout = '1'
    assert guard.local_sample()['background'] == .14
assert 'trend' in describe(list(range(100, 116)), [.1]*16)['flags']
assert 'load' in describe([100, 110]*4, [.1, .3]*4)['flags']
assert describe([1]*99, [0]*99)['p95'] is None
assert describe([1]*500, [0]*500)['p99'] == 1
assert evaluate({0: {0:[10]*8, 1:[5]*8, 2:[4]*8, 3:[3]*8}}, [0]*8)[1]['pairedRatio']['medianCI95'] == [.5,.5]
print('v1 control, ancestry, budget, calibration, pairing and rejection tests OK')
