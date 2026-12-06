"""Local, explicitly selected OBS controls for the Unity desktop."""


def install(app, source, started_locally):
    from fastapi import Request
    from starlette.concurrency import run_in_threadpool
    from starlette.responses import JSONResponse

    def names(response, key, name_key):
        return [item[name_key] for item in response.get(key, []) if item.get(name_key)]

    def state():
        from hotkey_deck import obs_request

        scenes = obs_request(source, 'GetSceneList')
        try:
            inputs = names(obs_request(source, 'GetInputList'), 'inputs', 'inputName')
        except ValueError:
            inputs = None
        try:
            replay_active = obs_request(source, 'GetReplayBufferStatus').get('outputActive')
        except ValueError:
            replay_active = None
        return {'scenes': names(scenes, 'scenes', 'sceneName'),
                'program_scene': scenes.get('currentProgramSceneName'),
                'inputs': inputs, 'replay_active': replay_active}

    @app.get('/api/unity/obs')
    async def obs_state(request: Request):
        if not started_locally(request):
            return JSONResponse({'error': 'Open OBS controls from this app.'}, 403)
        try:
            return await run_in_threadpool(state)
        except ValueError as error:
            return JSONResponse({'error': str(error)}, 409)

    @app.post('/api/unity/obs')
    async def obs_action(request: Request, payload: dict):
        if not started_locally(request):
            return JSONResponse({'error': 'Open OBS controls from this app.'}, 403)

        action, name = payload.get('action'), payload.get('name')
        if action in ('switch_scene', 'read_mute', 'set_mute') and (
                not isinstance(name, str) or not name.strip() or len(name) > 1024
                or any(ord(char) < 32 for char in name)):
            return JSONResponse({'error': 'Choose an OBS scene or input.'}, 400)

        if action == 'switch_scene':
            kind, data = 'SetCurrentProgramScene', {'sceneName': name}
            response = {'program_scene': name}
            failure = 'OBS could not switch scenes. Refresh OBS and check the selected scene.'
        elif action == 'read_mute':
            kind, data = 'GetInputMute', {'inputName': name}
            response = None
            failure = 'OBS could not read mute state. Choose an input with audio.'
        elif action == 'set_mute' and type(payload.get('muted')) is bool:
            muted = payload['muted']
            kind, data = 'SetInputMute', {'inputName': name, 'inputMuted': muted}
            response = {'input_muted': muted}
            failure = 'OBS could not change mute state. Check that the input still has audio.'
        elif action == 'save_replay':
            kind, data = 'SaveReplayBuffer', None
            response = {'ok': True}
            failure = 'OBS could not save the replay. Make sure its replay buffer is running.'
        else:
            return JSONResponse({'error': 'Choose a supported OBS action.'}, 400)

        from hotkey_deck import LOCK, obs_request

        def execute():
            if action == 'read_mute':
                return {'input_muted': obs_request(source, kind, data).get('inputMuted')}
            if not LOCK.acquire(blocking=False):
                raise ValueError('Wait for the previous OBS action.')
            try:
                obs_request(source, kind, data)
                return response
            finally:
                LOCK.release()

        try:
            return await run_in_threadpool(execute)
        except ValueError as error:
            message = str(error)
            if message == 'OBS could not complete the scene action. Check that the scene exists.':
                message = failure
            return JSONResponse({'error': message}, 409)
