"""No-network regression tests for the setup-only companion."""
import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory
from unittest.mock import patch
from Mac import kit_setup as setup

class SetupTest(unittest.TestCase):
    def setUp(self):
        self.idle = dict(protocol='kit_setup_v1',build='0.5.0',phase='Calibration',block=0,
                         profileReady=True,outputLocked=True,dry=True,kit=False,output=0,target=0,
                         paused=False,draft=False,calibration=False,guarded=False,bench=False)
        self.stock = dict(self.idle,kit=True,boardId='604FE0',boardFw='1.1',tracking=True,controllerValid=True)

    def refuse(self, state, *commands):
        for cmd in commands:
            with self.subTest(command=cmd), self.assertRaises(ValueError):
                setup.allow_setup(state,cmd)

    def test_zero_link_and_edit(self):
        setup.allow_setup(self.idle,'connect')
        self.refuse(self.idle,'bench-request','pulse','start-9007','go','resume','up')
        setup.allow_setup(self.stock,'edit')
        self.refuse(self.stock,'bench-request','pulse','cal-on','next','up','start-9007')
        draft=dict(self.stock,draft=True)
        for cmd in ('up','down','drop','t-low','t-high','p-low','p-high','cal-off'):
            setup.allow_setup(draft,cmd)
        self.refuse(draft,'connect','bench-request','go','pulse')

    def test_stop_and_stale_state(self):
        for change in (dict(paused=True),dict(kit=False),dict(outputLocked=False),
                       dict(boardId='other'),dict(bench=True),dict(output=1),dict(tracking=False)):
            s={**self.stock,'guarded':True,**change}
            self.refuse(s,'bench-request','pulse','up','cal-on')
            for cmd in ('stop','cal-off','drop','release'):
                setup.allow_setup(s,cmd)
        self.refuse({**self.stock,'protocol':'pilot_dry_v3'},'edit','up','connect','bench-request')

    def test_settings_are_only_records(self):
        with TemporaryDirectory() as d, patch.object(setup,'SETTINGS',Path(d)), patch.object(setup,'BASELINE',Path(d)/'missing'):
            name=setup.save_draft(dict(self.stock,t0=0))
            record=json.loads((Path(d)/name).read_text())
            self.assertFalse(record['verified_on_person'])
            self.assertEqual(record['kind'],'settings_only')
            self.assertIsNone(record['reference'])
            self.assertTrue(record['outputLocked'])
            for k in (dict(output=1),dict(outputLocked=False),dict(calibration=True),dict(bench=True)):
                with self.assertRaises(ValueError):
                    setup.save_draft({**self.stock,**k})
