from types import ModuleType, SimpleNamespace
import sys
import unittest
from unittest.mock import patch

from fastapi import FastAPI
from fastapi.testclient import TestClient


class ObsProducerApiTest(unittest.TestCase):
    def setUp(self):
        from unity_obs_api import install

        self.calls = []
        self.requests = {
            'GetSceneList': {'scenes': [{'sceneName': 'Game'}, {'sceneName': 'Break'}],
                             'currentProgramSceneName': 'Game'},
            'GetInputList': {'inputs': [{'inputName': 'Mic/Aux'}]},
            'GetReplayBufferStatus': {'outputActive': True},
            'GetInputMute': {'inputMuted': False},
            'SetCurrentProgramScene': {}, 'SetInputMute': {}, 'SaveReplayBuffer': {},
        }

        def obs_request(source, kind, data=None):
            self.assertEqual(source, 'local-source')
            self.calls.append((kind, data))
            response = self.requests[kind]
            if isinstance(response, ValueError):
                raise response
            return response

        from threading import Lock
        obs = ModuleType('hotkey_deck')
        obs.obs_request, obs.LOCK = obs_request, Lock()
        module_patch = patch.dict(sys.modules, {'hotkey_deck': obs})
        module_patch.start()
        self.addCleanup(module_patch.stop)
        app = FastAPI()
        install(app, 'local-source', lambda request: request.headers.get('x-test-local') == 'yes')
        self.client = TestClient(app, headers={'x-test-local': 'yes'})

    def test_state_reports_scenes_inputs_and_replay_without_changes(self):
        response = self.client.get('/api/unity/obs')
        self.assertEqual(response.status_code, 200)
        self.assertEqual(response.json(), {'scenes': ['Game', 'Break'], 'program_scene': 'Game',
                                           'inputs': ['Mic/Aux'], 'replay_active': True})
        self.assertEqual(self.calls, [('GetSceneList', None), ('GetInputList', None),
                                      ('GetReplayBufferStatus', None)])

    def test_unavailable_replay_leaves_scene_controls_available(self):
        self.requests['GetReplayBufferStatus'] = ValueError('Replay buffer is not available.')
        response = self.client.get('/api/unity/obs')
        self.assertEqual(response.status_code, 200)
        self.assertIsNone(response.json()['replay_active'])
        self.assertEqual(response.json()['program_scene'], 'Game')

    def test_local_actions_use_fixed_obs_operations(self):
        cases = (
            ({'action': 'switch_scene', 'name': 'Break'},
             ('SetCurrentProgramScene', {'sceneName': 'Break'}), {'program_scene': 'Break'}),
            ({'action': 'read_mute', 'name': 'Mic/Aux'},
             ('GetInputMute', {'inputName': 'Mic/Aux'}), {'input_muted': False}),
            ({'action': 'set_mute', 'name': 'Mic/Aux', 'muted': True},
             ('SetInputMute', {'inputName': 'Mic/Aux', 'inputMuted': True}), {'input_muted': True}),
            ({'action': 'save_replay'}, ('SaveReplayBuffer', None), {'ok': True}),
        )
        for payload, call, result in cases:
            with self.subTest(action=payload['action']):
                self.calls.clear()
                response = self.client.post('/api/unity/obs', json=payload)
                self.assertEqual(response.status_code, 200)
                self.assertEqual(response.json(), result)
                self.assertEqual(self.calls, [call])

    def test_remote_and_unrecognized_requests_never_reach_obs(self):
        remote_headers = {'x-test-local': 'no'}
        self.assertEqual(self.client.get('/api/unity/obs', headers=remote_headers).status_code, 403)
        self.assertEqual(self.client.post('/api/unity/obs', headers=remote_headers,
                                         json={'action': 'save_replay'}).status_code, 403)
        for payload in ({'action': 'StartStream'}, {'action': []},
                        {'action': 'switch_scene', 'name': '\n'},
                        {'action': 'set_mute', 'name': 'Mic/Aux', 'muted': 'true'}):
            self.assertEqual(self.client.post('/api/unity/obs', json=payload).status_code, 400)
        self.assertEqual(self.calls, [])
