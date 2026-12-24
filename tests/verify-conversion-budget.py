"""A failed p95 block must never start an unplanned second block."""
import io
from pathlib import Path
import sys
import tempfile
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'tools'))
import measurement_guard as guard

with tempfile.TemporaryDirectory() as directory:
    s = guard.Session(Path(directory), io.StringIO())
    s.design = None
    blocks = []
    def batch(run, calibration, size, attempt, times, loads):
        blocks.append((calibration, size, attempt))
        times.extend([1.0] * size)
        loads.extend([0.0] * size)
    s.batch = batch
    s.sample = lambda: None
    s.status = lambda *args: None
    bad = [{'cv': .2, 'flags': ['dispersion']}]
    with patch.object(guard, 'evaluate', return_value=bad):
        try:
            s.execute(None, lambda: {}, 100, max_blocks=1)
            raise AssertionError('failed block was accepted')
        except guard.Unusable as error:
            assert 'budget exhausted' in str(error)
    assert blocks == [(True, 5, 0), (False, 100, 0)]
print('single-block p95 budget rejection OK')

with tempfile.TemporaryDirectory() as directory:
    s = guard.Session(Path(directory), io.StringIO())
    s.design = None
    blocks = []
    def unstable(run, calibration, size, attempt, times, loads):
        blocks.append((calibration, size, attempt))
        times.extend([1.0, 1.0, 1.0, 1.0, 5.0][:size])
        loads.extend([0.0] * size)
    s.batch = unstable
    s.sample = lambda: None
    s.status = lambda *args: None
    try:
        s.execute(None, lambda: {}, 100, max_blocks=1, max_calibration_attempts=1)
        raise AssertionError('unstable calibration was accepted')
    except guard.Unusable as error:
        assert 'remaining calibration budget exhausted' in str(error)
    assert blocks == [(True, 5, 0)]
print('remaining calibration budget rejection OK')
