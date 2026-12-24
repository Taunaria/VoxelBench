"""Between-process statistics. Never treat inner-loop ticks as independent trials."""
import math
import statistics as stats


def quality(cv):
    if cv is None:
        return None
    return ('sehr stabil' if cv <= .03 else 'stabil' if cv <= .05 else
            'eingeschränkt' if cv <= .10 else 'instabil')


def describe(values, loads):
    n = len(values)
    if n < 4 or len(loads) != n or any(v < 0 or not math.isfinite(v) for v in values):
        raise ValueError('incomplete timing block')
    ordered = sorted(values)
    median = stats.median(values)
    mad = stats.median(abs(x - median) for x in values)
    cv = stats.stdev(values) / stats.mean(values) if min(values) > 0 else None
    # Invert the two-sided sign test, coverage >= 95% for iid continuous observations.
    k, tail = 0, 0
    while 2 * (tail + math.comb(n, k)) <= .05 * 2**n:
        tail += math.comb(n, k)
        k += 1
    interval = [ordered[k-1], ordered[-k]] if k else None
    def corr(x):
        return stats.correlation(x, values) if min(x) < max(x) and min(values) < max(values) else None
    time_r, load_r = corr(list(range(n))), corr(loads)
    drift = stats.linear_regression(list(range(n)), values).slope * (n-1) / median if median else None
    flags = []
    if cv is None:
        flags.append('resolution')
    elif cv > .10:
        flags.append('dispersion')
    if abs(time_r or 0) >= .75 and abs(drift or 0) > .05:
        flags.append('trend')
    if abs(load_r or 0) >= .75 and max(loads)-min(loads) >= .10 and (cv or 0) > .03:
        flags.append('load')
    return dict(n=n, p50=median, mad=mad, cv=cv, quality=quality(cv), medianCI95=interval,
                p95=ordered[math.ceil(.95*n)-1] if n >= 100 else None,
                p99=ordered[math.ceil(.99*n)-1] if n >= 500 else None,
                outliers=[i+1 for i, v in enumerate(values) if abs(v-median) > 3.5*1.4826*mad],
                drift=drift, timeR=time_r, loadR=load_r, flags=flags)


def evaluate(groups, loads):
    results = []
    for key, variants in groups.items():
        ref = next(iter(variants))
        if len(variants) not in (3, 4) or len(loads) % len(variants):
            raise ValueError('unbalanced group')
        for variant, values in variants.items():
            row = dict(key=key, variant=variant, **describe(values, loads))
            if variant != ref:
                row['reference'] = ref
                if min(variants[ref]) > 0 and min(values) > 0:
                    row['pairedRatio'] = describe([a/b for a, b in zip(values, variants[ref], strict=True)], loads)
                    if row['pairedRatio']['flags']:
                        row['flags'].append('paired')
                else:
                    row['flags'].append('unresolved pair')
            results.append(row)
    if not results:
        raise ValueError('empty series')
    return results
