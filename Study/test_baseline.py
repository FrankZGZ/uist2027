"""Synthetic sessions only. Run with python3 -m unittest discover -s Study."""
import csv
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from baseline import summarize


class StudySummaryTest(unittest.TestCase):
    def test_ring_pairs_and_frame_quality(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / 'ring_trials.csv'
            fields = ('participant dry_run task stance condition block trial attempt practice width_m '
                      'path_length_m direction completed clean_completion mt_s tracking_valid_s '
                      'first_output_s entry_s').split()
            with path.open('w', newline='') as f:
                w = csv.writer(f)
                w.writerow(fields)
                for si, stance in enumerate(['Wall', 'Free']):
                    for ci, condition in enumerate(['Baseline', 'Tactile', 'Discomfort']):
                        for trial in range(12):
                            push = trial < 6
                            delay = (1 if push else 3) if si == 0 and ci == 2 else 0
                            ok = not (si == 0 and ci == 2 and trial == 6)
                            mt = 1 + delay if ok else 30
                            w.writerow(['P01', 1, 'ring_wire_v1', stance, condition, 3*si+ci+1, trial, 2,
                                        0, .04, .25, 'push' if push else 'pull', int(ok), int(ok),
                                        mt, .9*mt, 'NaN', 1])
                w.writerow(['P01', 1, 'ring_wire_v1', 'Wall', '', 0, 0, 1, 1, .04, .25, 'push', 1, 1, 99, 0, '', 1])
            with (Path(folder) / 'ring_frames.csv').open('w', newline='') as f:
                w = csv.writer(f)
                w.writerow(('stance condition block trial attempt phase practice paused timed_dt_s '
                            't_unity_s body_sample_new tracking_valid').split())
                for attempt, t, fresh in [(1, 0, 1), (2, 2, 1), (2, 2.01, 0), (2, 2.02, 1)]:
                    w.writerow(['Wall', 'Baseline', 1, 0, attempt, 'Task', 0, 0, .01, t, fresh, 1])
            summarize(path)

            def read(suffix):
                with (Path(folder) / ('ring_trials_' + suffix + '.csv')).open(newline='') as f:
                    return list(csv.DictReader(f))

            self.assertFalse((Path(folder) / 'ring_trials_steering.csv').exists())
            self.assertEqual(len(read('cells')), 12)
            d = next(r for r in read('cells') if r['stance'] == 'Wall' and
                     r['condition'] == 'Discomfort' and r['direction'] == 'pull')
            self.assertEqual((d['n_trials'], d['n_timeout'], d['first_output_delay_s']), ('6', '1', ''))
            self.assertAlmostEqual(float(d['clean_completion']), 5/6)
            self.assertAlmostEqual(float(d['tracking_fraction']), .9)
            mt = {r['direction']: float(r['wall_minus_free_d_minus_t'])
                  for r in read('contrasts') if r['metric'] == 'mt_s'}
            self.assertEqual(mt, {'push': 1, 'pull': 3, 'equal_push_pull': 2})
            quality = read('quality')
            self.assertEqual(len(quality), 72)
            self.assertEqual(quality[0]['timed_frames'], '3')
            self.assertAlmostEqual(float(quality[0]['app_hz']), 100)
            self.assertAlmostEqual(float(quality[0]['valid_body_updates_per_s']), 50)
            self.assertEqual(quality[1]['app_hz'], '')

    def test_ring_missing_direction_and_wrong_geometry(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / 'ring_trials.csv'
            with path.open('w', newline='') as f:
                w = csv.writer(f)
                w.writerow(('participant dry_run task stance condition block trial attempt practice width_m '
                            'path_length_m direction completed mt_s').split())
                for i, stance in enumerate(['Free', 'Wall']):
                    for j, cond in enumerate(['Tactile', 'Discomfort']):
                        w.writerow(['P01', 1, 'ring_wire_v1', stance, cond, 1 + i*3 + j, 0, 1, 0, .04, .25, 'push', 1, 2])
            summarize(path)
            with (Path(folder) / 'ring_trials_contrasts.csv').open(newline='') as f:
                mt = {r['direction']: r['wall_minus_free_d_minus_t']
                      for r in csv.DictReader(f) if r['metric'] == 'mt_s'}
            self.assertEqual(mt, {'push': '0.0', 'equal_push_pull': ''})
            path.write_text(path.read_text().replace('0.04', '0.08'))
            with self.assertRaises(ValueError):
                summarize(path)

    def test_differences_and_missing_data(self):
        with TemporaryDirectory() as folder:
            path = Path(folder) / 'example_trials.csv'
            with path.open('w', newline='') as f:
                out = csv.writer(f)
                out.writerow('participant dry_run stance condition practice width_m direction completed mt_s steering_id exit_inside'.split())
                for stance, delay in [('Wall', 2), ('Free', 1)]:
                    for cond in ['Baseline', 'Tactile', 'Discomfort']:
                        for width in [.02, .04, .08]:
                            for direction in ['push', 'pull']:
                                for rep in range(2):
                                    duration = 1 + .1 * .25 / width + (delay if cond == 'Discomfort' else 0)
                                    done = not (stance == 'Wall' and cond == 'Discomfort' and width == .02 and direction == 'pull')
                                    out.writerow(['P01', 1, stance, cond, 0, width, direction, int(done),
                                                  duration if done else 30, .25 / width, rep if done else ''])
                out.writerow(['P01', 1, 'Wall', '', 1, .02, 'pull', 1, 99, 12.5, 1])
                out.writerow(['P01', 0, 'Wall', 'Tactile', 0, .02, 'pull', 0, 30, 12.5, ''])
            summarize(path)

            def read(suffix):
                with path.with_name('example_trials_' + suffix + '.csv').open(newline='') as f:
                    return list(csv.DictReader(f))

            blocks = read('steering')
            self.assertEqual(len(blocks), 7)
            wall_d = next(r for r in blocks if r['stance'] == 'Wall' and r['condition'] == 'Discomfort')
            self.assertEqual((wall_d['n_trials'], wall_d['n_completed'], wall_d['n_timeout']), ('12', '10', '2'))
            self.assertAlmostEqual(float(wall_d['slope_b_s_per_id']), .1)
            self.assertEqual(float(wall_d['exit_inside_rate']), .5)
            self.assertEqual(next(r for r in blocks if r['dry_run'] == '0')['mean_mt_s'], '')
            mt = {(r['width_m'], r['direction']): r['wall_minus_free_d_minus_t']
                  for r in read('contrasts') if r['metric'] == 'mt_s' and r['dry_run'] == '1'}
            self.assertEqual(mt[('0.02', 'pull')], '')
            self.assertEqual(float(mt[('0.04', 'push')]), 1)
            self.assertTrue(read('baseline'))


if __name__ == '__main__':
    unittest.main()
