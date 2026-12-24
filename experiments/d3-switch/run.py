"""Exploratory paired attribution. The unchanged D3 v2 run decides performance."""
from datetime import datetime
import hashlib
import json
import os
from pathlib import Path
from statistics import median, geometric_mean
import subprocess
import sys
import uuid

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT/'tools'))
from measurement_guard import controlled

DLL = ROOT/'artifacts/bin/SwitchStudy/release/SwitchStudy.dll'
ARMS = ['legacy', 'indexed', 'footprint']


def read(path, series, repeats):
    obj = json.loads(path.read_bytes())
    rows = obj['results']
    if (obj['series'] != series or obj['repeats'] != repeats or obj['frequency'] <= 0 or
            obj['pid'] <= 0 or len(rows) != repeats*9):
        raise ValueError('incomplete process')
    for i, row in enumerate(rows):
        e, r = divmod(i, repeats*3)
        n, slot = divmod(r, 3)
        s = row['sample']
        if (row['edge'] != 16 << e or n != row['round'] or slot != row['slot'] or
                row['variant'] != (slot+series+n-1) % 3 or s['up'] <= 0 or s['down'] <= 0 or
                s['ticks'] <= s['up']+s['down'] or s['demoteAt'] != 2048 or
                s['promoteAt'] < 4096 or s['bytes'] <= 0):
            raise ValueError('invalid trace')
    return obj


def summarize(archive):
    groups = {arm: [] for arm in ARMS}
    detail = []
    pids = set()
    last = None
    for series in range(1, len(list(archive.glob('[0-9]*.json')))+1):
        obj = read(archive/f'{series}.json', series, 9)
        begin = datetime.fromisoformat(obj['started'])
        if obj['pid'] in pids or (last and begin < last):
            raise ValueError('overlap or PID reuse')
        pids.add(obj['pid'])
        last = datetime.fromisoformat(obj['finished'])
        if begin >= last:
            raise ValueError('clock')
        for v, arm in enumerate(ARMS):
            values = []
            for edge in (16, 32, 64):
                samples = [r['sample'] for r in obj['results'] if r['variant'] == v and r['edge'] == edge]
                if len({s['promoteAt'] for s in samples}) != 1:
                    raise ValueError('unstable policy')
                data = {field: median(s[field] for s in samples) * 1e9/obj['frequency']
                        for field in ('ticks', 'up', 'down')}
                values.append(data['ticks'])
                detail.append(dict(series=series, edge=edge, arm=arm, promoteAt=samples[0]['promoteAt'],
                                   allocated=median(s['bytes'] for s in samples), **data))
            groups[arm].append(geometric_mean(values))
    if len(pids) not in (12, 24):
        raise ValueError('incomplete block')
    return groups, detail


def main():
    archive = ROOT/'artifacts/d3-switch'/uuid.uuid4().hex
    archive.mkdir(parents=True)
    print(archive, flush=True)
    digest = hashlib.sha256(DLL.read_bytes()).hexdigest()
    def probe(calibration, series):
        directory = archive/'calibration' if calibration else archive
        directory.mkdir(exist_ok=True)
        path = directory/f'{series}.json'
        if hashlib.sha256(DLL.read_bytes()).hexdigest() != digest:
            raise ValueError('binary changed')
        repeats = 3 if calibration else 9
        with path.open('xb') as out, path.with_suffix('.stderr').open('xb') as err:
            subprocess.run(['dotnet', DLL, str(series), str(repeats)], env=dict(os.environ, DOTNET_TieredCompilation='0'),
                           stdout=out, stderr=err, check=True)
        doc = read(path, series, repeats)
        return (datetime.fromisoformat(doc['finished'])-datetime.fromisoformat(doc['started'])).total_seconds()

    def evaluate():
        groups, detail = summarize(archive)
        (archive/'summary.json').write_text(json.dumps(dict(dll=digest, groups=groups, detail=detail), indent=2))
        return {('density', 'checkpoint-study'): groups}

    controlled(ROOT, 'd3-switch', probe, evaluate, 12, archive)


if __name__ == '__main__':
    if len(sys.argv) > 1:
        directory = Path(sys.argv[1])
        groups, detail = summarize(directory)
        saved = json.loads((directory/'summary.json').read_bytes())
        if saved['groups'] != groups or saved['detail'] != detail:
            raise ValueError('archive mismatch')
        print('Switch study replay OK', len(detail))
    else:
        main()
