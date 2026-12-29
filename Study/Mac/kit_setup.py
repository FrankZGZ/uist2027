"""Setup commands and one-way reference data. Never send a saved setting to a kit."""
from datetime import datetime
from pathlib import Path
import csv
import hashlib
import json
import re

PROTOCOL = 'kit_setup_v1'
VERSION = '0.5.0'
SETTINGS = Path(__file__).resolve().parent / 'Calibration'
BASELINE = SETTINGS / 'P9007_baseline.json'


def allow_setup(s, command):
    if (s.get('protocol') != PROTOCOL or s.get('build') != VERSION or
            s.get('phase') != 'Calibration' or s.get('block') != 0):
        raise ValueError('Select TA Ring Setup 0.5.0 in the headset.')
    if command in ('stop','release','cal-off','drop'):
        return
    if s.get('paused'):
        if command=='resume':
            return
        raise ValueError('Setup is paused.')
    locked = (s.get('outputLocked') is True and s.get('dry') is True and
              s.get('output') == 0 and s.get('target') == 0 and not s.get('calibration'))
    board = s.get('kit') is True and s.get('boardId')=='604FE0'
    if locked and not s.get('bench'):
        if command=='connect' and not s.get('kit') and s.get('profileReady'):
            return
        if command=='edit' and not s.get('draft'):
            return
        if command in ('zero','rom','length') and s.get('tracking'):
            if command=='length' and not s.get('controllerValid'):
                raise ValueError('Right controller not tracked.')
            if command=='rom' and not s.get('zeroSet'):
                raise ValueError('Capture the straight pose first.')
            return
        if (command=='bench-request' and board and s.get('guarded') is True and
                not s.get('draft') and s.get('tracking') and s.get('controllerValid')):
            return
    if command in ('up','down','t-low','t-high','p-low','p-high'):
        if locked and s.get('draft') is True and not s.get('bench'):
            return
        if (board and s.get('guarded') is True and s.get('calibration') is True and
            s.get('outputLocked') is False and s.get('tracking') and s.get('controllerValid')
            and not s.get('bench') and not s.get('draft')):
            return
    raise ValueError('Unavailable in the current setup state.')


def select_baseline(folder,stem,destination=BASELINE):
    """Set one explicit, completed reference. Never infer one from latest file time."""
    if not re.fullmatch(r'study_DRY_P9007_\d{8}_\d{6}_\d{3}',stem):
        raise ValueError('Unexpected baseline ID')
    tables={k:Path(folder)/(stem+'_'+k+'.csv') for k in
            ['frames','trials','events','questionnaire','pilot_quality','pilot_summary']}
    def read(k):
        with tables[k].open(encoding='utf-8-sig',newline='') as source:
            return list(csv.DictReader(source))
    q,=read('pilot_quality')
    trials=read('trials')
    events=read('events')
    conditions=read('pilot_summary')
    scored=[t for t in trials if t['practice']=='0']
    if (q['profile']!='pilot_dry_v3' or q['complete']!='1' or q['output_locked']!='1'
        or len(scored)!=32 or len(trials)!=40 or len(conditions)!=8 or
        any(t['session_id']!=stem or t['dry_run']!='1' for t in trials) or
        any(t['session_id']!=stem for t in events) or not any(t['event']=='phase Done' for t in events)):
        raise ValueError('This baseline is incomplete or incompatible')
    measure,=[r['event'] for r in events if r['event'].startswith('pilot calibration zero=')]
    zero,length=map(float,re.fullmatch(r'pilot calibration zero=([-.\d]+) L=([.\d]+)',measure).groups())
    obj=dict(reference=stem, participant='P9007',practice=8,scored=32,
             hits=sum(int(t['target_hit']) for t in scored), zero_deg=zero,reach_m=length,
             conditions=conditions,sha256={k:hashlib.sha256(p.read_bytes()).hexdigest() for k,p in tables.items()})
    destination.parent.mkdir(parents=True,exist_ok=True,mode=0o700)
    tmp=destination.with_suffix('.tmp')
    tmp.write_text(json.dumps(obj,indent=2)+'\n')
    tmp.replace(destination)
    return obj


def reference():
    try:
        item=json.loads(BASELINE.read_text())
        return {k:item[k] for k in ('reference','participant','practice','scored','hits','zero_deg','reach_m')}
    except (OSError,KeyError,TypeError,ValueError):
        return None


def save_draft(state):
    if (state.get('protocol')!=PROTOCOL or state.get('build')!=VERSION or
            state.get('outputLocked') is not True or state.get('bench') or state.get('output')!=0
            or state.get('paused') or state.get('calibration')):
        raise ValueError('Stop output before saving.')
    fields = ('build','boardId','boardFw','electrodes','zeroSet','romSet','elbowZero','elbowRom',
              'length','t0','t1','p0','p1','outputLocked')
    record = {k:state.get(k) for k in fields}
    record.update(reference=(reference() or {}).get('reference'),kind='settings_only',verified_on_person=False)
    SETTINGS.mkdir(parents=True,exist_ok=True,mode=0o700)
    dst=SETTINGS/('P9007_settings_'+datetime.now().strftime('%Y%m%d_%H%M%S_%f')+'.json')
    with dst.open('x') as f:
        json.dump(record,f,indent=2,allow_nan=False)
    return dst.name
