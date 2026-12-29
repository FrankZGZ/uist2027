"""Validate one dry pilot, without pooling tasks or calculating a fatigue model."""
import csv
import math
import re
import statistics
import sys
from collections import defaultdict
from pathlib import Path

PROFILE = 'pilot_dry_v3'
STANCES = {'pilot_dry_v2': ('Free', 'Wall'), PROFILE: ('Standing', 'SeatedSupported')}


def read_rows(path, session, profile=None):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        for row in csv.DictReader(stream):
            if profile is None:
                profile = row.get('profile')
            if (None in row or None in row.values() or profile not in STANCES or
                    row.get('profile') != profile or row.get('session_id') != session or
                    row.get('protocol_version', '2') != profile[-1] or
                    (row.get('stance') and row['stance'] not in STANCES[profile])):
                raise ValueError(f'Invalid columns or mixed sessions in {path}')
            yield row


def check_score(row):
    n = int(row['sequence_no'])
    if not 1 <= n <= 40:
        raise ValueError(f'Unexpected trial number {n}')
    half, i = divmod(n-1, 20)
    practice = i < 4
    order = i//2 if practice else (i-4)//8
    segment = ('P' if practice else 'S') + str(2*half + order + 1)
    expected = dict(stance=STANCES[row.get('profile', 'pilot_dry_v2')][half], task='TA' if order == half else 'Ring',
                    direction='push' if i % 2 == half else 'pull', segment_id=segment,
                    dry_run='1', practice=str(int(practice)), condition='NONE' if practice else 'B',
                    trial_uid=f'T{n:02}', anchor_id='A'+str(half+1))
    if any(row[k] != v for k,v in expected.items()):
        raise ValueError(f'Unexpected pilot schedule at {n}')
    if row['task'] == 'TA' and any(row[k] for k in ('crossings','contact_time_s','clean_completion','outside_fraction','time_outside_s')):
        raise ValueError(f'Wire score in TA at {n}')
    if row['target_hit'] != str(int(row['completed']=='1' and row['exit_inside']=='1')):
        raise ValueError(f'Inconsistent hit at {n}')


def check_shadow(row):
    """Only an angle-domain prediction. A valid dry record has no outgoing command."""
    if (row.get('output_locked') != '1' or row.get('soft_limit_active') not in ('0', '1')
            or row.get('command_level') or row.get('command_accepted')
            or row.get('command_sent_s') not in ('', 'NaN')):
        raise ValueError('Dry output lock or command record invalid')
    active = row['soft_limit_active'] == '1'
    ramp = float(row['soft_limit_ramp_01'])
    dt = float(row['timed_dt_s'])
    if not math.isfinite(dt) or dt < 0 or not 0 <= ramp <= 1 or (not active and ramp != 0):
        raise ValueError('Invalid simulated soft limit value')
    if active:
        if (row['phase'] != 'Task' or row['paused'] != '0' or dt <= 0 or
                any(row[key] != '1' for key in ('tracking_valid','in_zone',
                        'controller_position_valid','controller_rotation_valid'))):
            raise ValueError('Soft limit outside valid timed movement')
        angle = float(row['flexion_deg'])
        if not math.isfinite(angle) or abs(ramp - max(0, min(1, (angle-55)/20))) > .0003:
            raise ValueError('Ramp inconsistent with recorded angle')
    return dt, active, ramp


def summarize_pilot(path):
    path = Path(path)
    if not path.name.endswith('_trials.csv'):
        raise ValueError('Pass the original study_*_trials.csv')
    stem = path.name[:-len('_trials.csv')]
    def file(kind):
        return path.with_name(stem+'_'+kind+'.csv')
    trials = list(read_rows(path,stem))
    if not trials:
        raise ValueError('No trial rows')
    profile = trials[0]['profile']
    cells = defaultdict(list)
    for n,r in enumerate(trials,1):
        check_score(r)
        if int(r['sequence_no']) != n:
            raise ValueError(f'Missing or duplicate trial at {n}')
        if r['practice']=='0':
            cells[r['stance'],r['segment_id'],r['task'],r['direction']].append(r)
    surveys = list(read_rows(file('questionnaire'),stem,profile))
    if [r['segment_id'] for r in surveys] != ['', 'S1', 'S2', 'S3', 'S4'][:len(surveys)]:
        raise ValueError('Unexpected survey order')
    events = list(read_rows(file('events'),stem,profile))
    anchors = sum(r['event'].startswith('stance anchor ') for r in events)
    confirmations = [r['event'] for r in events if r['event'].startswith('stance confirmed target=')]
    expected = [f'stance confirmed target={pose} source=right_A' for pose in STANCES[profile]]
    poses = [r for r in events if r['event'].startswith('stance anchor ')]
    if profile == PROFILE:
        if confirmations != expected[:len(confirmations)] or [
                (r['anchor_id'],r['stance']) for r in poses] != list(zip(('A1','A2'), STANCES[profile]))[:len(poses)]:
            raise ValueError('Unexpected stance confirmation or anchor order')
    headings = {}
    for r in poses:
        heading = re.search(r'fwd=\(([^)]+)\)',r['event'])
        if heading:
            x,_,z = map(float,heading[1].split(';'))
            headings[r['anchor_id']] = (x,z)
    # Ignore frames from interrupted attempts. Include the clipped exit interval
    # even though Unity marks that frame Feedback.
    by_attempt = {(r['trial_uid'],r['attempt']) for r in trials if r['practice']=='0'} if profile == PROFILE else set()
    traces = defaultdict(lambda: [0.,0.,0.,0.])
    geometry = defaultdict(list)
    moving = duplicates = moving_new = moving_valid = 0
    finished = any(r['event']=='phase Done' for r in events)
    frames = new = valid = hands = reversals = 0
    max_gap = 0
    previous = None
    for r in read_rows(file('frames'),stem,profile):
        frames += 1
        outputs = ('armed','output_intensity','target_intensity','command_level','command_accepted')
        if profile == PROFILE and any(k not in r for k in outputs):
            raise ValueError('Missing dry run fields')
        if any(float(r.get(k) or '0') != 0 for k in outputs) or not r['armed'] or not r['output_intensity']:
            raise ValueError('Nonzero or missing output flag in dry pilot')
        if profile == PROFILE:
            dt, active, ramp = check_shadow(r)
            key = r['trial_uid'], r['attempt']
            if key in by_attempt and r['phase']=='Task' and r['paused']=='0' and dt > 0:
                trace = traces[key]
                trace[0] += dt
                trace[1] += dt if active else 0
                trace[2] += dt*ramp
                trace[3] = max(trace[3],ramp)
        running = r.get('phase') == 'Task' and r.get('trial_state') == 'Running' and r.get('paused') == '0'
        if running:
            moving += 1
            duplicates += int(r['body_sample_new'] != '1')
        if r['body_sample_new'] != '1':
            continue
        stamp = float(r['body_sample_time_s'])
        if not math.isfinite(stamp):
            raise ValueError('Invalid body timestamp')
        if previous is not None:
            max_gap = max(max_gap,stamp-previous)
            reversals += int(stamp<=previous)
        previous = stamp
        new += 1
        hands += int(r['hand_valid'])
        valid += int(r['four_valid'])
        if running:
            moving_new += 1
            moving_valid += int(r['four_valid'])
            anchor = r['anchor_id']
            def point(joint):
                if r[joint+'_valid'] == '1':
                    xyz = tuple(float(r[joint+'_'+k]) for k in 'xyz')
                    if all(map(math.isfinite,xyz)):
                        return xyz
            sh, el, wr, other = map(point, ('shoulder','elbow','wrist','opposite_shoulder'))
            for key, a, b in [('upper_arm_m',sh,el), ('forearm_m',el,wr)]:
                if a and b:
                    geometry[anchor,key].append(math.dist(a,b))
            if sh and other and anchor in headings:
                fx,fz = headings[anchor]
                dx,dz = sh[0]-other[0], sh[2]-other[2]
                if math.hypot(dx,dz)>1e-6:
                    yaw = math.degrees(math.atan2(dx*fx+dz*fz,dx*fz-dz*fx))
                    geometry[anchor,'abs_shoulder_yaw_deg'].append(abs(yaw))
    complete = len(trials)==40 and len(surveys)==5 and anchors==2 and frames>0 and finished
    if profile == PROFILE:
        trace_ok = all(abs(traces[r['trial_uid'],r['attempt']][0]-float(r['mt_s'])) < .001
                       for r in trials if r['practice']=='0')
        complete = complete and confirmations == expected and moving_new > 0 and trace_ok
    quality = dict(complete=int(complete),trials=len(trials),surveys=len(surveys),anchors=anchors,
                   frames=frames,body_samples=new,hand_valid_fraction=hands/new if new else None,
                   four_valid_fraction=valid/new if new else None,nonincreasing_timestamps=reversals,
                   max_body_gap_s=max_gap if new>1 else None,profile=profile,confirmations=len(confirmations),
                   task_frames=moving,task_frames_without_new_body=duplicates,task_body_samples=moving_new,
                   task_four_valid_fraction=moving_valid/moving_new if moving_new else None)
    if profile == PROFILE:
        quality.update(output_locked=1, trace_times_match=int(trace_ok),
                       shadow_paths=sum(t[1]>0 for t in traces.values()),
                       shadow_active_s=sum(t[1] for t in traces.values()))
    # New samples only. These are tracker estimates, not anatomical measurements.
    for anchor in ('A1','A2'):
        for metric in ('abs_shoulder_yaw_deg','upper_arm_m','forearm_m'):
            values = geometry[anchor,metric]
            quality[anchor+'_median_'+metric] = statistics.median(values) if values else None
            quality[anchor+'_n_'+metric] = len(values)
    with file('pilot_quality').open('w',newline='',encoding='utf8') as out:
        writer = csv.DictWriter(out,fieldnames=list(quality))
        writer.writeheader()
        writer.writerow(quality)
    metrics = ['mt_s','exit_error_m','mean_dev_m','max_dev_m','travel_m','mean_flexion_deg',
               'max_shoulder_back_m','contact_time_s','outside_fraction']
    shadow_fields = ['shadow_paths','shadow_active_s','shadow_time_fraction','shadow_ramp_time_mean','shadow_ramp_peak'] if profile == PROFILE else []
    with file('pilot_summary').open('w',newline='',encoding='utf8') as out:
        writer = csv.writer(out)
        writer.writerow(['stance','segment_id','task','direction','n','completed','hits','hit_rate',
                         'four_valid_time_fraction',*metrics,*shadow_fields])
        for key,rows in cells.items():
            done = [r for r in rows if r['completed']=='1']
            def mean(metric):
                values = [float(r[metric]) for r in done if r[metric] and math.isfinite(float(r[metric]))]
                return statistics.mean(values) if values else None
            duration = sum(float(r['mt_s']) for r in rows)
            four = sum(float(r['four_valid_s']) for r in rows)
            hits = sum(int(r['target_hit']) for r in rows)
            shadow = []
            if profile == PROFILE:
                ts = [traces[r['trial_uid'],r['attempt']] for r in rows]
                total = sum(t[0] for t in ts)
                active = sum(t[1] for t in ts)
                shadow = [sum(t[1]>0 for t in ts),active,active/total if total else None,
                          sum(t[2] for t in ts)/total if total else None,max(t[3] for t in ts)]
            writer.writerow([*key,len(rows),len(done),hits,hits/len(rows),
                             min(1.,four/duration) if duration else None,*(mean(m) for m in metrics),*shadow])
    print(file('pilot_summary'),file('pilot_quality'),quality,sep='\n')
    return quality


if __name__ == '__main__':
    if len(sys.argv) != 2:
        sys.exit('Pass one study_*_trials.csv file')
    summarize_pilot(sys.argv[1])
