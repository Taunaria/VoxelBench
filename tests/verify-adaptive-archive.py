"""Offline v1 regression. Replay existing complete archives without launching a benchmark."""
import contextlib
import io
import json
import math
import os
from pathlib import Path
import runpy
import statistics
import subprocess
import sys
import tempfile
from unittest.mock import patch

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT/'tools'))
import measurement_guard as guard


def check(stats, values):
    n = len(values)
    mid = statistics.median(values)
    assert stats['n'] == n and stats['p50'] == mid
    assert stats['mad'] == statistics.median(abs(x-mid) for x in values)
    if min(values) > 0:
        mean = sum(values)/n
        cv = (sum((x-mean)**2 for x in values)/(n-1))**.5/mean
        assert math.isclose(stats['cv'], cv, abs_tol=1e-12)
    else:
        assert stats['cv'] is None
    k = {8: 0, 12: 2, 16: 3, 24: 6}[n]
    assert stats['medianCI95'] == [sorted(values)[k], sorted(values)[-1-k]]
    assert stats['p95'] is None and stats['p99'] is None


def verify_primary(block, source, control, n):
    from hashlib import sha256
    frozen = json.loads((control/'plan.json').read_bytes())
    raw = (ROOT/'tools/measurement-plan-v2.json').read_bytes()
    assert frozen['plan'] == json.loads(raw)
    assert block['planSha256'] == frozen['sha256'] == sha256(raw).hexdigest()
    d3 = frozen['label'] == 'd3'
    comparisons = frozen['plan'][frozen['label']]
    assert len(block['primary']) == len(comparisons) == (5 if d3 else 4)
    for result, (op, alternative, baseline) in zip(block['primary'], comparisons, strict=True):
        assert (result['operation'], result['alternative'], result['baseline']) == (op, alternative, baseline)
        worlds = frozen['plan']['strata'][op]
        keys = [k[:-1] for k in source if k[-1] == baseline and k[-2] == op and k[0] in worlds]
        assert len(keys) == 3*len(worlds)
        assert sorted(keys) == sorted(tuple(k) for k in result['keys'])
        def combine(v):
            return [math.prod(source[(*key, v)][i]**(1/len(keys)) for key in keys) for i in range(n)]
        a, b = combine(alternative), combine(baseline)
        ratios = [x/y for x, y in zip(a, b, strict=True)]
        for actual, expected in zip(result['ratios'], ratios, strict=True):
            assert math.isclose(actual, expected, rel_tol=1e-10)
        for field, values in [('ratio', ratios), ('candidate', a), ('reference', b)]:
            stat = result['stats'][field]
            assert math.isclose(stat['p50'], statistics.median(values), rel_tol=1e-10)
            assert math.isclose(stat['cv'], statistics.stdev(values)/statistics.mean(values), abs_tol=1e-10)
        # Exact two-sided sign test, simultaneous over nine effects and two looks.
        order = sorted(ratios)
        cutoff = max(k for k in range(n//2) if sum(math.comb(n,i) for i in range(k+1))*36 <= .05*2**n)
        assert all(math.isclose(x,y,rel_tol=1e-10) for x,y in
                   zip([order[cutoff], order[-1-cutoff]], result['familyCI95'], strict=True))
        lo, hi = order[cutoff], order[-1-cutoff]
        expected = ('unusable' if result['flags'] else 'faster' if hi < .95 else 'slower' if lo > 1.05
                    else 'equivalent' if lo >= .95 and hi <= 1.05 else 'inconclusive')
        assert result['decision'] == expected
    assert sum(bool(c['flags']) for c in block['primary']) == block['primaryFailed']


def verify(archive, control):
    raw = json.loads((archive/'summary.json').read_bytes())
    if isinstance(raw, list):
        source = {(r['scenario'], r.get('phase'), r['edge'], r['operation'], r['variant']):
                  r['process_medians_ns'] for r in raw}
    else:
        source = {(r['Name'], r['Edge'], op, r['Format']): m['ProcessMediansNs']
                  for r in raw['Cases'] for op, m in r['Operations'].items()}
    report = json.loads((control/'status.json').read_bytes())
    events = list(map(json.loads, (control/'events.jsonl').read_text().splitlines()))
    trials = [x for x in events if x['event'] == 'process']
    timings = [x for x in trials if not x['calibration']]
    if isinstance(raw, list) and (control/'plan.json').exists():
        fixed = json.loads((control/'plan.json').read_bytes()).get('twoBlocks', False)
        assert json.loads((archive/'context.json').read_bytes()).get('twoBlocks', False) is fixed
        if fixed:
            assert [x['series'] for x in timings] == list(range(1, 25))
            assert [x['attempt'] for x in timings] == [0]*12 + [1]*12
            assert [x['completed'] for x in events if x['event'] == 'planned_continuation'] == [12]
            assert [len(json.loads(p.read_bytes())['times']) for p in sorted(control.glob('block-*.json'))] == [12, 24]
    assert len(trials) == report['started'] == report['valid'] + report['rejected']
    assert len(timings) == len(next(iter(source.values())))
    for file in sorted(control.glob('block-*.json')):
        block = json.loads(file.read_bytes())
        n = len(block['times'])
        assert block['times'] == [x['seconds'] for x in timings[:n]]
        assert block['loads'] == [x['background'] for x in timings[:n]]
        check(block['duration'], block['times'])
        assert len(block['rows']) == len(source)
        assert block['flagged'] == sum(bool(r['flags']) for r in block['rows'])
        seen = set()
        for row in block['rows']:
            key = tuple(row['key'])
            identity = (*key, row['variant'])
            assert identity not in seen
            seen.add(identity)
            values = source[identity][:n]
            check(row, values)
            if 'reference' in row:
                base = source[(*key, row['reference'])][:n]
                if min(values) and min(base):
                    check(row['pairedRatio'], [v/b for v, b in zip(values, base, strict=True)])
                else:
                    assert 'unresolved pair' in row['flags']
        if block.get('primary'):
            verify_primary(block, source, control, n)
    assert n == len(timings)
    if block.get('primaryFailed', block['flagged']) or block['duration']['flags']:
        assert report['status'] == 'failed' and report['valid'] == 0
    print(len(source), 'metrics including paired effects and intervals independently checked')


def replay(archive, control, tmp, local):
    # Reuse the production entry points, redirecting writes, telemetry and lock to a private fixture.
    d3 = (archive/'1.json').exists()
    filename = 'tools/run-d3-diagnostic.py' if d3 else 'experiments/va2/run.py'
    module = runpy.run_path(str(ROOT/filename))
    main = module['main']
    sandbox = tmp/('local' if local else 'host')
    sandbox.mkdir()
    (sandbox/'tests').symlink_to(ROOT/'tests')
    main.__globals__.update(ROOT=sandbox, controlled=guard.controlled, output=lambda *args: '1')
    report = json.loads((control/'status.json').read_bytes())
    args = [filename]
    if d3:
        ctx = json.loads((archive/'context.json').read_bytes())
        args.append(ctx['runs'][0]['command'][-2])
        if ctx.get('twoBlocks'):
            args.append('--two-blocks')
    else:
        ctx = json.loads((archive/'context.json').read_bytes())
        args += [ctx['Mode']] + ([ctx['Selected']] if ctx['Selected'] else [])
    env = {}
    if not local:
        grant = next(e['grant'] for e in map(json.loads, (control/'events.jsonl').read_text().splitlines())
                     if e['event'] == 'host' and e['grant']['observed'])
        # Frozen time is only for the archived grant. No write to the real coordinator.
        stem = sandbox/f'resource-{grant["reservationId"]}.{grant["phaseId"]}'
        guard.publish(Path(str(stem)+'.contract.json'), grant)
        env = dict(CTF_MEASUREMENT_CONTRACT=str(stem)+'.contract.json',
                   CTF_MEASUREMENT_REPORT=str(stem)+'.report.json')
    execute = subprocess.run
    main.__globals__["platform"].platform()  # Resolve OS metadata before mocking commands.
    def replay_command(command, **kw):
        if command[0] == sys.executable:
            return execute(command, stdout=subprocess.DEVNULL, **kw)
        if command == ['uptime']:
            return subprocess.CompletedProcess(command, 0, 'archive')
        assert command[0:3] == ['/usr/bin/time', '-l', 'dotnet']
        directory = archive/'calibration' if not (sandbox/'measuring').exists() else archive
        series = command[7] if d3 else command[6]
        ext = '.json' if d3 else '.jsonl'
        data = (directory/(series+ext)).read_bytes()
        err = (directory/(series+'.stderr.txt')).read_bytes()
        if not d3:
            kw['stdout'].write(data)
        return subprocess.CompletedProcess(command, 0, data, err if d3 else err.decode())

    previous = guard.Session.status
    def status(self, value, reason=None):
        if value == 'measuring':
            (sandbox/'measuring').touch()
        previous(self, value, reason)

    code = 0
    clean = {k: v for k, v in os.environ.items() if not k.startswith('CTF_MEASUREMENT_')}
    with patch.dict(os.environ, {**clean, **env}, clear=True), patch.object(sys, 'argv', args), \
         patch.object(guard.tempfile, 'gettempdir', return_value=str(sandbox)), \
         patch.object(guard.Session, 'status', status), patch.object(guard.time, 'sleep'), \
         patch.object(guard, 'now', return_value=0 if local else grant['sampledAt']), \
         patch.object(guard, 'local_sample', return_value=dict(background=.225, cores=10, critical=False)), \
         patch.object(subprocess, 'run', replay_command), contextlib.redirect_stdout(io.StringIO()):
        try:
            if d3:
                main(guard.controlled)
            else:
                main(*args[1:])
        except SystemExit as error:
            code = error.code
    actual = json.loads(next(sandbox.glob('artifacts/measurement-control/*/status.json')).read_bytes())
    assert code == (75 if actual['status'] == 'failed' else 0)
    assert actual['started'] == report['started'] and actual['cv'] == report['cv']
    assert actual['status'] == report['status']
    print(filename, 'standalone' if local else 'v1', 'offline replay OK', code)


if __name__ == '__main__':
    if not __debug__:
        raise RuntimeError('Run without -O')
    for argument in sys.argv[1:]:
        archive = Path(argument).resolve()
        control = Path(json.loads((archive/'control.json').read_bytes())['path'])
        verify(archive, control)
        if not (control/'plan.json').exists():
            print('Historical or diagnostic profile, no v2 primary replay')
            continue
        for local in (False, True):
            with tempfile.TemporaryDirectory() as name:
                replay(archive, control, Path(name), local)
