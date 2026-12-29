"""Per-session summaries for the elbow steering study (standard library only).

Fixed-width sessions use paired posture contrasts, with legacy fits only for old tunnel logs.
Count every formal trial for completion. Report endpoint accuracy, MT and movement
measures for completed trials only. Keep participant and dry-run strata separate.
"""
import csv
import math
import statistics
import sys
from collections import defaultdict
from pathlib import Path

BASELINE_METRICS = [
    'mt_s', 'mean_dev_m', 'crossings', 'max_head_back_m', 'max_shoulder_back_m',
    'outside_fraction', 'exit_inside', 'completed',
    'head_travel_m', 'mean_flexion_deg', 'time_in_zone_s', 'dose_intensity_s',
    'near_mean_dev_m', 'far_mean_dev_m',
]
RING_METRICS = BASELINE_METRICS + [
    'clean_completion', 'contact_time_s', 'retreats', 'retreat_time_s', 'entry_delay_s',
    'travel_m', 'mean_speed_m_s', 'near_time_s', 'far_time_s',
    'near_flexion_deg', 'far_flexion_deg', 'near_shoulder_back_m', 'far_shoulder_back_m',
    'tracking_fraction', 'shoulder_fraction', 'zone_fraction', 'first_output_delay_s',
    'first_output_from_near_m', 'max_shoulder_rise_m',
]
CELL_KEYS = ['participant', 'dry_run', 'stance', 'width_m', 'direction']
BLOCK_KEYS = ['participant', 'dry_run', 'stance', 'condition']


def _finite_floats(rows, col):
    vals = []
    for r in rows:
        raw = r.get(col, '')
        if raw == '' or raw is None:
            continue
        try:
            v = float(raw)
            if math.isfinite(v):
                vals.append(v)
        except ValueError:
            pass
    return vals


def _avg(rows, col):
    vals = _finite_floats(rows, col)
    return statistics.mean(vals) if vals else None


def _ols_steering(rows):
    """Ordinary least squares fit for MT = a + b * ID."""
    pairs = []
    for r in rows:
        try:
            x = float(r.get('steering_id', 'nan'))
            y = float(r.get('mt_s', 'nan'))
            if math.isfinite(x) and math.isfinite(y):
                pairs.append((x, y))
        except ValueError:
            pass
    n = len(pairs)
    if n < 2:
        return None, None, None
    xs = [p[0] for p in pairs]
    ys = [p[1] for p in pairs]
    mx = statistics.mean(xs)
    my = statistics.mean(ys)
    sxx = sum((x - mx) ** 2 for x in xs)
    syy = sum((y - my) ** 2 for y in ys)
    if sxx <= 1e-12:
        return None, None, None
    sxy = sum((x - mx) * (y - my) for x, y in pairs)
    slope = sxy / sxx
    intercept = my - slope * mx
    r2 = (sxy ** 2) / (sxx * syy) if syy > 1e-12 else None
    return intercept, slope, r2


def _number(row, field):
    vals = _finite_floats([row], field)
    return vals[0] if vals else None


def _derive(row):
    mt = _number(row, 'mt_s')
    for key in ('tracking', 'shoulder', 'zone'):
        name = 'time_in_zone_s' if key == 'zone' else key + '_valid_s'
        duration = _number(row, name)
        if duration is not None and mt and mt > 0:
            row[key + '_fraction'] = duration / mt
    first, entry = _number(row, 'first_output_s'), _number(row, 'entry_s')
    if first is not None and entry is not None:
        row['first_output_delay_s'] = first - entry


def _attempt(row):
    return tuple(row[k] for k in ('stance', 'condition', 'block', 'trial', 'attempt'))


def _quality(frames, dest, trials):
    """Only adjacent frames of a final formal attempt contribute intervals."""
    intervals = defaultdict(list)
    updated, bad, counts = defaultdict(int), defaultdict(int), defaultdict(int)
    previous = None
    with frames.open(encoding='utf-8-sig', newline='') as f:
        for r in csv.DictReader(f):
            dt = _number(r, 'timed_dt_s')
            if (r['practice'] != '0' or r['phase'] != 'Task' or r['paused'] != '0'
                    or not dt or dt <= 0 or _attempt(r) not in trials):
                previous = None
                continue
            key, t = _attempt(r), _number(r, 't_unity_s')
            counts[key] += 1
            if t is None:
                bad[key] += 1
                previous = None
                continue
            if previous and previous[0] == key:
                delta = t - previous[1]
                if delta > 0:
                    intervals[key].append(delta)
                    if r['body_sample_new'] == '1' and r['tracking_valid'] == '1':
                        updated[key] += 1
                else:
                    bad[key] += 1
            previous = key, t

    with dest.open('w', encoding='utf-8', newline='') as f:
        out = csv.writer(f)
        out.writerow(['participant', 'dry_run', 'stance', 'condition', 'block', 'trial', 'attempt', 'direction',
                      'timed_frames', 'valid_intervals', 'bad_timestamps', 'app_hz', 'valid_body_updates_per_s',
                      'median_dt_ms', 'p95_dt_ms', 'max_dt_ms', 'tracking_fraction', 'shoulder_fraction'])
        for key, trial in trials.items():
            ds = sorted(intervals[key])
            span = sum(ds)
            stats = [len(ds) / span, updated[key] / span, 1000 * statistics.median(ds),
                     1000 * ds[math.ceil(.95 * len(ds)) - 1], 1000 * ds[-1]] if ds else [None] * 5
            out.writerow([trial['participant'], trial['dry_run'], *key, trial['direction'], counts[key], len(ds),
                          bad[key], *stats, trial.get('tracking_fraction'), trial.get('shoulder_fraction')])


def summarize(path: Path):
    with path.open(encoding='utf-8-sig', newline='') as f:
        all_rows = list(csv.DictReader(f))

    if any(row.get("profile") in ("pilot_dry_v2", "pilot_dry_v3") for row in all_rows):
        from pilot40 import summarize_pilot
        return summarize_pilot(path)
    ring = bool(all_rows and 'task' in all_rows[0])
    metrics = RING_METRICS if ring else BASELINE_METRICS
    cells, blocks, trials = defaultdict(list), defaultdict(list), {}
    if ring and len({(r['participant'], r['dry_run']) for r in all_rows}) != 1:
        raise ValueError('Use one original ring session per file, with no mixed participants or dry runs.')
    for row in all_rows:
        # Accept legacy logs without pooling their unannounced catch trials.
        if row['practice'] != '0' or row.get('probe', '0') != '0':
            continue
        if ring:
            if (row['task'] != 'ring_wire_v1' or _number(row, 'width_m') != .04 or
                    _number(row, 'path_length_m') != .25 or row['direction'] not in ('push', 'pull')):
                raise ValueError('Unexpected ring protocol or mixed geometries in {}'.format(path))
            if _attempt(row) in trials:
                raise ValueError('Duplicate ring trial in {}'.format(path))
            _derive(row)
            trials[_attempt(row)] = row
        if 'max_head_back_m' not in row:
            row['max_head_back_m'] = row.get('max_step_back_m', '')
        cells[tuple(row[k] for k in CELL_KEYS) + (row['condition'],)].append(row)
        blocks[tuple(row[k] for k in BLOCK_KEYS)].append(row)

    def finished(rows):
        return [r for r in rows if r['completed'] == '1']

    def metric(rows, name):
        return _avg(rows if name in ('completed', 'clean_completion') else finished(rows), name)

    def difference(a, b):
        return None if a is None or b is None else a - b

    def output(suffix):
        return path.with_name(path.stem + '_' + suffix + '.csv')

    with output('baseline').open('w', encoding='utf-8', newline='') as f:
        w = csv.writer(f)
        w.writerow(CELL_KEYS + ['condition', 'n_trials', 'n_completed', 'baseline_trials',
                               'baseline_completed', 'metric', 'mean', 'baseline_mean', 'delta', 'change_pct'])
        for key, rows in sorted(cells.items()):
            if key[-1] == 'Baseline':
                continue
            base = cells.get(key[:-1] + ('Baseline',), [])
            for m in metrics:
                a, b = metric(rows, m), metric(base, m)
                delta = difference(a, b)
                pct = 100.0 * delta / b if b and delta is not None and m in ('mt_s', 'mean_dev_m') else None
                w.writerow([*key, len(rows), len(finished(rows)), len(base), len(finished(base)), m, a, b, delta, pct])

    suffixes = ['baseline', 'contrasts']
    if ring:
        suffixes.append('cells')
        with output('cells').open('w', encoding='utf-8', newline='') as f:
            w = csv.writer(f)
            w.writerow(CELL_KEYS + ['condition', 'n_trials', 'n_completed', 'n_timeout'] + metrics)
            for key, rows in sorted(cells.items()):
                n = len(finished(rows))
                w.writerow([*key, len(rows), n, len(rows) - n, *(metric(rows, m) for m in metrics)])
        frames = path.with_name(path.name[:-len('_trials.csv')] + '_frames.csv')
        if path.name.endswith('_trials.csv') and frames.is_file():
            _quality(frames, output('quality'), trials)
            suffixes.append('quality')
    else:
        # Backward compatibility for the original multi-width sessions.
        suffixes.append('steering')
        with output('steering').open('w', encoding='utf-8', newline='') as f:
            w = csv.writer(f)
            w.writerow(BLOCK_KEYS + [
                'n_trials', 'n_completed', 'n_timeout', 'completion_rate', 'exit_inside_rate',
                'intercept_a_s', 'slope_b_s_per_id', 'r_squared', 'mean_mt_s', 'mean_dev_m',
                'mean_outside_fraction', 'near_mean_dev_m', 'far_mean_dev_m',
                'mean_time_in_zone_s', 'mean_dose_intensity_s', 'mean_max_head_back_m', 'mean_max_shoulder_back_m',
            ])
            for key, rows in sorted(blocks.items()):
                done = finished(rows)
                w.writerow([
                    *key, len(rows), len(done), len(rows) - len(done), len(done) / len(rows), _avg(done, 'exit_inside'),
                    *_ols_steering(done), _avg(done, 'mt_s'), _avg(done, 'mean_dev_m'), _avg(done, 'outside_fraction'),
                    _avg(done, 'near_mean_dev_m'), _avg(done, 'far_mean_dev_m'), _avg(done, 'time_in_zone_s'),
                    _avg(done, 'dose_intensity_s'), _avg(done, 'max_head_back_m'), _avg(done, 'max_shoulder_back_m'),
                ])

    with output('contrasts').open('w', encoding='utf-8', newline='') as f:
        w = csv.writer(f)
        w.writerow(['participant', 'dry_run', 'width_m', 'direction', 'metric',
                    'wall_d', 'wall_t', 'free_d', 'free_t', 'wall_d_minus_t', 'free_d_minus_t',
                    'wall_minus_free_d_minus_t'])
        matched = {(p, dry, width, direction) for p, dry, _, width, direction, _ in cells}
        paired = defaultdict(dict)
        for p, dry, width, direction in sorted(matched):
            groups = [cells.get((p, dry, stance, width, direction, condition), [])
                      for stance in ('Wall', 'Free') for condition in ('Discomfort', 'Tactile')]
            for m in metrics:
                values = [metric(rows, m) for rows in groups]
                wall, free = difference(*values[:2]), difference(*values[2:])
                result = [*values, wall, free, difference(wall, free)]
                w.writerow([p, dry, width, direction, m, *result])
                if ring:
                    paired[p, dry, width, m][direction] = result
        for (p, dry, width, m), dirs in sorted(paired.items()):
            # A timeout must never give the other direction extra weight.
            def both(i):
                vals = [dirs[d][i] for d in ('push', 'pull') if d in dirs]
                return statistics.mean(vals) if len(vals) == 2 and None not in vals else None
            w.writerow([p, dry, width, 'equal_push_pull', m, *(both(i) for i in range(7))])

    for suffix in suffixes:
        print(output(suffix))


if __name__ == '__main__':
    paths = [Path(x) for x in sys.argv[1:]] or list(
        (Path(__file__).resolve().parents[1] / '5_APIs/2_Unity_API/ElbowLogs').glob('study_*_trials.csv')
    )
    if not paths:
        sys.exit('No Unity study trials found. Pass a study_*_trials.csv path.')
    for p in paths:
        summarize(p)
