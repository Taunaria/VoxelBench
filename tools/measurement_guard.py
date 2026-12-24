"""VoxelBench v1 measurement session. One lock from admission through verification."""
import fcntl
import json
import os
from pathlib import Path
import statistics
import subprocess
import tempfile
import threading
import time
import uuid

from measurement_plan import PLAN, DIGEST, primary
from measurement_quality import describe, evaluate, quality


class Unusable(Exception):
    pass


def now():
    return time.time_ns() // 1_000_000


def publish(path, value):
    temp = path.with_name(path.name + '.' + uuid.uuid4().hex)
    with temp.open('x') as out:
        json.dump(value, out, allow_nan=False, ensure_ascii=False)
    temp.replace(path)


def local_sample():
    # macOS ps is smoothed and expressed per logical core. Count control ancestors.
    lines = subprocess.check_output(['/bin/ps', '-axo', 'pid=,ppid=,%cpu='], text=True, timeout=2)
    rows = [(int(pid), int(parent), float(cpu)) for pid, parent, cpu in
            (line.split() for line in lines.splitlines())]
    own = {os.getpid()}
    if not any(pid in own for pid, _, _ in rows):
        raise Unusable('process table incomplete')
    while True:
        previous = len(own)
        own.update(pid for pid, parent, _ in rows if parent in own)
        if previous == len(own):
            break
    cores = os.cpu_count()
    background = min(1., sum(cpu for pid, _, cpu in rows if pid not in own) / (100*cores))
    def probe(*args):
        return subprocess.run(args, timeout=2, capture_output=True, text=True).stdout.strip()
    pressure = probe('/usr/sbin/sysctl', '-n', 'kern.memorystatus_vm_pressure_level')
    thermal = probe('/usr/bin/osascript', '-l', 'JavaScript', '-e',
                    'ObjC.import("Foundation"); $.NSProcessInfo.processInfo.thermalState')
    return dict(background=background, cores=cores, pressure=pressure, thermal=thermal,
                critical=pressure == '4' or thermal in ('2', '3'))


class Session:
    def __init__(self, path, log):
        self.path, self.log = path, log
        self.start = now()
        self.started = self.excluded = 0
        self.cv = self.error = self.report = self.grant = None
        self.mode = 'full'
        self.loads = []
        self.mutex = threading.Lock()
        self.stop = threading.Event()
        self.ids = {}
        self.bound = False

    def record(self, event, **info):
        self.log.write(json.dumps(dict(at=now(), event=event, **info), ensure_ascii=False) + '\n')

    def connect(self):
        grant, report = (os.getenv('CTF_MEASUREMENT_' + key) for key in ('CONTRACT', 'REPORT'))
        if grant is None and report is None:
            return self.standalone()
        if not grant or not report:
            raise Unusable('partial handover')
        self.grant = Path(grant)
        try:
            prefix, phase, suffix, ext = self.grant.name.split('.')
            run = prefix.removeprefix('resource-')
            if (not self.grant.is_absolute() or prefix != 'resource-'+str(uuid.UUID(run))
                    or phase != str(uuid.UUID(phase)) or (suffix, ext) != ('contract', 'json')
                    or Path(report) != self.grant.with_name(prefix+'.'+phase+'.report.json')
                    or os.path.lexists(report)):
                raise ValueError()
        except ValueError:
            raise Unusable('invalid or replayed paths')
        self.ids = dict(reservationId=run, phaseId=phase)
        self.sample()
        self.report = Path(report)
        # Process ancestry must be acknowledged by the host. No second quiet window.
        deadline = time.monotonic() + 12
        while not self.bound:
            if time.monotonic() >= deadline:
                raise Unusable('process not confirmed')
            time.sleep(.5)
            self.sample()

    def standalone(self):
        deadline = time.monotonic() + 1800
        window = []
        while time.monotonic() < deadline:
            data = local_sample()
            self.record('window', **data)
            window = (window + [data])[-8:]
            loads = sorted(x['background'] for x in window)
            if (len(window) == 8 and not any(x['critical'] for x in window)
                    and statistics.median(loads) <= .5 and loads[-2] <= .75
                    and (1-data['background'])*data['cores'] >= min(2, data['cores'])):
                return
            time.sleep(5)
        raise Unusable('local capacity unavailable')

    def sample(self):
        with self.mutex:
            if self.error:
                raise Unusable(self.error)
            try:
                if self.grant:
                    if self.grant.is_symlink() or self.grant.stat().st_size > 16384:
                        raise ValueError('invalid contract file')
                    g = json.loads(self.grant.read_bytes())
                    c = g['capacity']
                    times = [g[k] for k in ('grantedAt', 'sampledAt', 'expiresAt')]
                    if (type(g['version']) is not int or g['version'] != 1 or g['resourceClass'] != 'exclusive'
                            or any(g[k] != v for k, v in self.ids.items())
                            or not all(type(t) is int for t in times)
                            or not 0 < times[0] <= self.start <= now() < times[2]
                            or not times[0] <= times[1] <= now() or times[2]-times[1] > 15000
                            or getattr(self, 'granted', times[0]) != times[0]
                            or getattr(self, 'last', 0) > times[1]
                            or type(g['stage']) is not int or not 1 <= g['stage'] <= 5
                            or g['mode'] not in ('full', 'limited', 'calibration')
                            or hasattr(self, 'last') and self.mode != g['mode']
                               and (self.mode, g['mode']) != ('calibration', 'limited')
                            or g['disturbed'] is not False or g['events'] != []
                            or type(g['observed']) is not bool or self.bound and not g['observed']
                            or type(c['cores']) is not int or c['cores'] <= 0
                            or not all(0 <= c[k] <= 1 for k in ('background', 'median', 'p90'))
                            or not 0 <= c['available'] <= c['cores']
                            or c['pressure'] == 'critical' or c['thermal'] in ('critical', 'serious', 'throttled')):
                        raise ValueError('expired, changed or disturbed grant')
                    self.granted, self.last = times[:2]
                    self.bound, self.mode = g['observed'], g['mode']
                    self.record('host', grant=g)
                else:
                    c = local_sample()
                    self.record('local', **c)
                    if c['critical'] or (len(self.loads) >= 2 and min(self.loads[-2:]+[c['background']]) >= .75):
                        raise ValueError('local overload')
                self.loads.append(c['background'])
            except Exception as exc:
                self.error = str(exc)
                raise Unusable(self.error) from exc

    def status(self, status, reason=None):
        final = status in ('reliable', 'limited', 'failed')
        rejected = self.started if status == 'failed' else self.excluded
        data = dict(version=1, **self.ids, status=status, started=self.started,
                    rejected=rejected, valid=self.started-rejected if final else 0,
                    startMs=self.start, endMs=now(), cv=self.cv, quality=quality(self.cv),
                    reason=reason, retry=status == 'retry')
        self.record('report', **data)
        publish(self.path/'status.json', data)
        if self.report:
            publish(self.report, data)
        if final:
            print(json.dumps(data, ensure_ascii=False), flush=True)

    def monitor(self):
        while not self.stop.wait(3):
            try:
                self.sample()
            except Unusable:
                break

    def batch(self, run, calibration, size, attempt, times, loads):
        for i in range(size):
            start = len(self.loads)
            self.sample()
            self.started += 1
            if calibration:
                self.excluded += 1
            self.status('calibrating' if calibration else 'measuring')
            series = len(times)+1
            before = time.monotonic()
            elapsed = run(calibration, series)
            self.sample()
            load = statistics.mean(self.loads[start:])
            times.append(elapsed)
            loads.append(load)
            self.record('process', calibration=calibration, attempt=attempt, series=series,
                        seconds=elapsed, wall=time.monotonic()-before, background=load)

    def execute(self, run, summarize, size, *, two_blocks=False, max_blocks=2, max_calibration_attempts=2):
        times, loads = [], []
        for attempt in range(max_calibration_attempts):
            self.batch(run, True, 5 if not attempt else 4, attempt, times, loads)
            stats = describe(times[1:], loads[1:])
            self.record('calibration', stats=stats, excluded='first process warmup')
            self.cv = stats['cv']
            if self.cv is not None and self.cv <= .05 and not stats['flags']:
                break
            if max_calibration_attempts == 1:
                raise Unusable('remaining calibration budget exhausted')
            self.retry(attempt, 'calibration failed')
        self.status('calibrated')
        deadline = time.monotonic()+12
        while self.mode == 'calibration':
            if time.monotonic() >= deadline:
                raise Unusable('no upgrade')
            time.sleep(.5)
            self.sample()
        if two_blocks and self.mode != 'full':
            raise Unusable('two planned blocks require full admission')
        times, loads = [], []
        for attempt in range(max_blocks):
            self.cv = None
            self.batch(run, False, size, attempt, times, loads)
            self.status('checking')
            groups = summarize()
            rows = evaluate(groups, loads)
            overall = describe(times, loads)
            self.sample()
            bad = sum(bool(r['flags']) for r in rows)
            targets = primary(self.design, groups, loads) if self.design else []
            decisive = [v for item in targets for v in item['stats'].values()] if targets else rows
            failures = sum(bool(t['flags']) for t in targets) if targets else bad
            self.cv = max(x['cv'] or 0 for x in [overall, *decisive])
            publish(self.path/f'block-{attempt+1}.json', dict(loads=loads, times=times, duration=overall,
                    primary=targets, planSha256=DIGEST if targets else None, primaryFailed=failures,
                    flagged=bad, rows=rows))
            # A predeclared second block is independent of the interim decision.
            # Both blocks count against the same budget and all observations stay.
            if two_blocks and not attempt:
                self.record('planned_continuation', completed=len(times), remaining=size)
                time.sleep(5)
                continue
            extend = targets and self.cv > .05 and not attempt and self.mode == 'full'
            if not failures and not overall['flags'] and not extend:
                return 'reliable' if self.mode == 'full' and self.cv <= .05 else 'limited'
            if attempt + 1 >= max_blocks:
                raise Unusable(f'budget exhausted: CV {self.cv:.4f}, {failures}/{len(targets or rows)} flagged')
            self.retry(attempt, f'CV {self.cv:.4f}, {failures}/{len(targets or rows)} flagged, duration {overall["flags"]}')

    def retry(self, attempt, reason):
        if attempt or self.mode != 'full':
            raise Unusable(reason)
        self.status('retry', reason)
        time.sleep(5)


def controlled(root, label, run, summarize, size, archive=None, design=None, *, two_blocks=False, max_blocks=2, max_calibration_attempts=2):
    if max_blocks not in (1, 2) or max_calibration_attempts not in (1, 2):
        raise ValueError('invalid block budget')
    if two_blocks and (design != 'd3' or PLAN['maxBlocks'] != 2):
        raise ValueError('two planned blocks require D3 v2')
    path = root/'artifacts'/'measurement-control'/(label+'-'+uuid.uuid4().hex)
    path.mkdir(parents=True)
    print(path, flush=True)
    lock = Path(tempfile.gettempdir())/'voxelbench-mac-measure.lock'
    with (path/'events.jsonl').open('x', buffering=1) as log, lock.open('a') as handle:
        s = Session(path, log)
        s.design = design
        if design:
            if design != label or size != PLAN['processesPerBlock']:
                raise ValueError('invalid primary design')
            publish(path/'plan.json', dict(plan=PLAN, sha256=DIGEST, label=label, twoBlocks=two_blocks))
            s.record('preregistered', sha256=DIGEST, label=label, twoBlocks=two_blocks)
        if archive:
            s.record('archive', path=str(archive))
            publish(archive/'control.json', dict(path=str(path)))
        try:
            try:
                fcntl.flock(handle, fcntl.LOCK_EX | fcntl.LOCK_NB)
            except BlockingIOError:
                if 'CTF_MEASUREMENT_CONTRACT' in os.environ:
                    s.connect()
                raise Unusable('shared lock busy')
            s.connect()
            s.record('plan', size=size, mode=s.mode, warmup=1, calibration=4, retries=int(s.mode=='full'))
            thread = threading.Thread(target=s.monitor, daemon=True)
            thread.start()
            try:
                status = s.execute(run, summarize, size, two_blocks=two_blocks, max_blocks=max_blocks,
                                   max_calibration_attempts=max_calibration_attempts)
            finally:
                s.stop.set()
                thread.join()
            s.sample()
            s.status(status)
        except BaseException as exc:
            s.status('failed', str(exc)[:500])
            if isinstance(exc, Unusable):
                raise SystemExit(75) from exc
            raise
