"""Regression checks for v2 and v3 pilots, independent of Unity and hardware."""
import csv
import tempfile
import unittest
from pathlib import Path

from baseline import summarize
from pilot40 import check_score, read_rows


class PilotTest(unittest.TestCase):
    def score(self, n):
        stance, i = divmod(n-1, 20)
        practice = i < 4
        order = i//2 if practice else (i-4)//8
        return dict(sequence_no=str(n), stance=['Free','Wall'][stance], task=['TA','Ring'][stance ^ order],
                    direction=['push','pull'][stance ^ (i%2)], dry_run='1', practice=str(int(practice)),
                    condition='NONE' if practice else 'B', anchor_id='A'+str(stance+1),
                    trial_uid=f'T{n:02}', segment_id=('P' if practice else 'S')+str(2*stance+1+order),
                    crossings='', contact_time_s='', clean_completion='', outside_fraction='', time_outside_s='',
                    completed='1', exit_inside='0', target_hit='0', mt_s='1', four_valid_s='0.8',
                    exit_error_m='0.03',mean_dev_m='0.01',max_dev_m='0.03',travel_m='0.26',
                    mean_flexion_deg='48', max_shoulder_back_m='0.01')

    def test_mixed_task_and_invalid_scores(self):
        for change in [dict(task='Ring'), dict(contact_time_s='0'), dict(target_hit='1'), dict(dry_run='0')]:
            with self.assertRaises(ValueError):
                check_score({**self.score(5), **change})

    def test_session_dispatch_and_partial(self):
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            def write(kind, rows):
                path = root / ('fixture_'+kind+'.csv')
                rows = [dict(r,session_id='fixture',profile='pilot_dry_v2') for r in rows]
                with path.open('w',newline='') as f:
                    w = csv.DictWriter(f,fieldnames=rows[0])
                    w.writeheader()
                    w.writerows(rows)
                return path

            write('frames',[dict(armed='0',output_intensity='0',body_sample_time_s='1',
                                 body_sample_new=str(i),hand_valid='0',four_valid='0') for i in [1,0]])
            write('events',[dict(event=e) for e in ['stance anchor a','stance anchor b','phase Done']])
            write('questionnaire',[dict(segment_id=x) for x in ('','S1','S2','S3','S4')])
            path = write('trials',[self.score(n) for n in range(1,41)])
            result = summarize(path)
            self.assertEqual((result['complete'],result['body_samples'],result['four_valid_fraction']),(1,1,0.0))
            with (root / 'fixture_pilot_summary.csv').open() as f:
                cells = list(csv.DictReader(f))
            self.assertEqual(len(cells),8)
            self.assertTrue(all(c['n']=='4' and c['hits']=='0' for c in cells))
            self.assertEqual(summarize(write('trials',[self.score(1)]))['complete'],0)
            with self.assertRaises(ValueError):
                list(read_rows(path,'another_session'))
            with self.assertRaises(ValueError):
                summarize(write('trials',[self.score(1),self.score(1)]))


class CurrentPilotTest(unittest.TestCase):
    def test_profile_and_posture(self):
        for n in range(1, 41):
            historic = PilotTest().score(n)
            check_score(historic)
            current = dict(historic,profile='pilot_dry_v3',stance='Standing' if n<=20 else 'SeatedSupported')
            check_score(current)
            with self.assertRaises(ValueError):
                check_score(dict(historic, profile='pilot_dry_v3'))
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / 'mixed.csv'
            path.write_text('session_id,protocol_version,profile,stance\ns,3,pilot_dry_v3,Standing\ns,2,pilot_dry_v2,Free\n')
            with self.assertRaises(ValueError):
                list(read_rows(path,'s'))

    def test_simulation_is_not_output(self):
        from pilot40 import check_shadow
        row = dict(output_locked='1',soft_limit_active='1',soft_limit_ramp_01='0.5',
                   phase='Task',paused='0',timed_dt_s='0.01',tracking_valid='1',
                   in_zone='1',controller_position_valid='1',controller_rotation_valid='1',
                   command_level='',command_accepted='',command_sent_s='NaN',flexion_deg='65')
        self.assertEqual(check_shadow(row),(.01,True,.5))
        self.assertEqual(check_shadow(dict(row,flexion_deg='54',soft_limit_ramp_01='0')),(.01,True,0))
        for k,v in [('output_locked','0'), ('command_level','1'), ('command_accepted','1'),
                    ('phase','Practice'), ('paused','1'), ('soft_limit_ramp_01','nan'),
                    ('in_zone','0'), ('tracking_valid','0'), ('timed_dt_s','0'), ('flexion_deg','80')]:
            with self.subTest(key=k), self.assertRaises(ValueError):
                check_shadow({**row,k:v})

    def test_console_denies_output_and_old_builds(self):
        from Mac.console import check_command
        ready = dict(protocol='pilot_dry_v3',build='0.4.0',outputLocked=True,dry=True,kit=False,
                     target=0,output=0)
        for cmd in ('stop','start-9007','resume'):
            check_command(ready,cmd)
        for cmd in ('connect','pulse','cal-on','start-1','next','up','go'):
            with self.assertRaises(ValueError):
                check_command(ready,cmd)
        for change in (dict(build='0.3.1'),dict(protocol='pilot_dry_v2'),dict(outputLocked=False),
                       dict(dry=False),dict(kit=True),dict(output=1),dict(target=1)):
            with self.assertRaises(ValueError):
                check_command({**ready,**change},'start-9007')
            check_command({**ready,**change},'stop')
