"""Development bridge to the preserved Sakura source. Credentials stay in memory."""
import argparse
import json
import os
from pathlib import Path
import socket
import stat
import sys
import threading
import time
from contextlib import asynccontextmanager
import asyncio

# The packaged embedded runtime uses a ._pth file, so the script directory is not
# added to sys.path automatically. Keep the bridge's sibling modules importable.
sys.path.insert(0, str(Path(__file__).resolve().parent))


def validate_source(value):
    source = Path(value).resolve()
    if not (source / 'app.py').is_file() or not (source / 'local_api_security.py').is_file():
        raise ValueError('Choose the existing Sakura source folder containing app.py.')
    return source


LINKED_PMX_PREFIX = '@linked-pmx/'
LINKED_LIVE2D_PREFIX = '@linked-live2d/'


def linked_library(source, format_name):
    try:
        linked = Path((source / f'linked-{format_name}-library.txt').read_text(encoding='utf-8-sig').strip())
        if linked.is_absolute() and not str(linked).startswith(('\\\\', '//')) and linked.is_dir():
            if linked == linked.resolve():
                return linked
    except (OSError, ValueError, RuntimeError):
        pass  # A disconnected or invalid optional library must not hide installed models.
    return None


def linked_pmx_library(source):
    return linked_library(source, 'pmx')


def walk_linked_windows_library(root, extension, exclude_items=False):
    pending = [root]
    while pending:
        directory = pending.pop()
        folders = []
        files = []
        try:
            with os.scandir(directory) as items:
                for entry in items:
                    if (entry.name.startswith('.') or entry.name == '__MACOSX'
                        or (exclude_items and directory == root and entry.name.casefold() == 'items')):
                        continue
                    try:
                        # DirEntry already has the directory bit. Skip textures before creating stat objects.
                        if not entry.is_dir(follow_symlinks=False) and not entry.name.lower().endswith(extension):
                            continue
                        if directory == root and extension == '.pmx' and entry.name.casefold() in {
                                'stage', 'stages', 'tools & props', 'tools and props'}:
                            continue
                        metadata = entry.stat(follow_symlinks=False)
                    except OSError:
                        continue
                    if metadata.st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
                        continue
                    if stat.S_ISDIR(metadata.st_mode):
                        folders.append(Path(entry.path))
                    elif stat.S_ISREG(metadata.st_mode) and entry.name.lower().endswith(extension):
                        files.append(entry.name)
        except OSError:
            continue
        # Windows directory entries already report links and junctions without resolving each file.
        pending.extend(sorted(folders, key=lambda path: path.name, reverse=True))
        yield directory, [], files


def read_catalog(source, on_progress=None, on_preview=None):
    entries = []
    locations = [(source / 'models', '', None, None)]
    for format_name, prefix, kind, extension in (
        ('pmx', LINKED_PMX_PREFIX, 'PMX', '.pmx'),
        ('live2d', LINKED_LIVE2D_PREFIX, 'Live2D', '.model3.json'),
    ):
        linked = linked_library(source, format_name)
        if linked is not None:
            locations.append((linked, prefix, kind, extension))
    for models, prefix, linked_kind, extension in locations:
        before = len(entries)
        base = models.resolve()
        checked_walk = bool(prefix) and os.name == 'nt'
        walk = (walk_linked_windows_library(base, extension, exclude_items=linked_kind == 'Live2D')
                if checked_walk else os.walk(models, followlinks=False))
        for root, folders, files in walk:
            if on_progress is not None:
                on_progress()
            folders[:] = sorted(name for name in folders if not name.startswith('.') and name != '__MACOSX'
                                and (prefix or name not in {'@linked-pmx', '@linked-live2d'})
                                and not (linked_kind == 'Live2D' and Path(root) == models and name.casefold() == 'items'))
            for name in sorted(files):
                kind = ('Live2D' if name.lower().endswith('.model3.json') else
                        'PMX' if name.lower().endswith('.pmx') else
                        'VRM' if name.lower().endswith('.vrm') else None)
                if not kind or (linked_kind and kind != linked_kind) or name.startswith('._'):
                    continue
                path = Path(root) / name
                if not checked_walk:
                    resolved = path.resolve()
                    if not resolved.is_relative_to(base) or (prefix and resolved != path):
                        continue
                relative = path.relative_to(models)
                section = relative.parts if prefix or len(relative.parts) < 2 else relative.parts[1:]
                if kind == 'PMX' and (section[0].casefold() in {'stage', 'stages', 'tools & props', 'tools and props'}
                                      or (path.name.casefold() == 'parallax joints.pmx' and 'fx' in {part.casefold() for part in section[:-1]})):
                    continue
                label = path.stem if len(relative.parts) <= 2 else path.parent.name
                if linked_kind == 'Live2D' and len(relative.parts) <= 2:
                    label = name[:-len(extension)]
                entries.append({'name': label, 'path': prefix + relative.as_posix(), 'format': kind})
                if on_preview and len(entries) - before == 16:
                    on_preview(entries[:])
        if on_preview and not prefix and 0 < len(entries) < 16:
            on_preview(entries[:])
    return entries


def package_files(selection, max_bytes, max_files):
    """Read a selected package with the same bounds as the existing importer."""
    import stat
    selection = Path(selection)
    def checked_stat(path):
        info = path.lstat()
        if stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise ValueError('Model imports cannot include symbolic links or junctions.')
        return info

    selected = checked_stat(selection)
    directory = stat.S_ISDIR(selected.st_mode)
    root = selection if directory else selection.parent
    files = selection.rglob('*') if directory else [selection]
    total = count = 0
    for file in files:
        info = checked_stat(file) if directory else selected
        if not stat.S_ISREG(info.st_mode):
            continue
        count += 1
        if count > max_files or info.st_size > max_bytes - total:
            raise ValueError('Model packages must be under 512 MB and 5,000 files.')
        with file.open('rb') as stream:
            content = stream.read(max_bytes - total + 1)
        total += len(content)
        if total > max_bytes:
            raise ValueError('Model packages must be under 512 MB and 5,000 files.')
        if len(content) != info.st_size or len(content) != checked_stat(file).st_size:
            raise ValueError('A model file changed during import. Try again after copying finishes.')
        yield file.relative_to(root).as_posix(), content


def import_selected(source, kind, selection=None, asset_kind='character'):
    if kind not in ('pmx', 'vrm', 'live2d'):
        raise ValueError('Choose PMX, VRM or Live2D.')
    if selection is None:
        # Like the web desktop picker, start in the designated models/<format> folder.
        start = source / 'models' / kind
        start.mkdir(parents=True, exist_ok=True)
        try:
            import tkinter
            from tkinter import filedialog
            window = tkinter.Tk()
        except (ImportError, OSError) as exc:
            raise RuntimeError('The Windows model picker could not start. Repair the Sakura installation and try again.') from exc
        window.withdraw()
        window.attributes('-topmost', True)
        try:
            selection = (filedialog.askopenfilename(title='Import a VRM character', filetypes=[('VRM model', '*.vrm')], initialdir=str(start), parent=window)
                         if kind == 'vrm' else filedialog.askdirectory(title='Choose the complete ' + kind.upper() + ' model folder', initialdir=str(start), parent=window))
        finally:
            window.destroy()
    if not selection:
        return {'cancelled': True}
    sys.path.insert(0, str(source))
    from model_import import import_package, MAX_BYTES, MAX_FILES
    return import_package(source / 'models', package_files(selection, MAX_BYTES, MAX_FILES), kind, asset_kind=asset_kind)


def install_unity_lifecycle(module, source=None):
    """Account/model UI starts without loading AI, audio, camera or automations."""
    service_context = None
    original_lifetime = module.app.router.lifespan_context
    service_lock = asyncio.Lock()
    mode = 'VTuber' if getattr(module, 'EDITION', 'companion') == 'vtuber' else 'Companion'
    revision = 0
    screen_enabled = False
    translation_enabled = False
    translation_revision = 0
    translation_engine = None
    translation_frames = TranslationFrames()
    translation_lock = asyncio.Lock()
    game_enabled = False
    tracked_game = None
    wake_service = None
    meetings = None
    from starlette.responses import JSONResponse
    from starlette.requests import Request

    @asynccontextmanager
    async def lifetime(app):
        try:
            yield
        finally:
            if meetings is not None:
                meetings.stop()
            if wake_service is not None:
                await asyncio.to_thread(wake_service.close)
            async with service_lock:
                if service_context is not None:
                    await service_context.__aexit__(None, None, None)
                else:
                    # Cold VTuber sessions may start outputs without ever starting AI services.
                    for name, member, action in (
                        ('live_chat', 'chat', 'stop'), ('spout_output', 'output', 'stop'),
                        ('ndi_output', 'output', 'stop'), ('virtual_camera', 'output', 'stop'),
                        ('nvidia_ar_tracker', 'tracker', 'stop'), ('nvidia_expressionapp_tracker', 'tracker', 'stop'),
                        ('vmc_sender', 'sender', 'stop'), ('cubism_editor', 'cubism_editor', 'disconnect'),
                        ('screen_audio', 'listener', 'stop'),
                    ):
                        loaded = sys.modules.get(name)
                        target = getattr(loaded, member, None)
                        method = getattr(target, action, None)
                        if callable(method):
                            try:
                                await asyncio.to_thread(method)
                            except Exception:
                                print(f'Could not stop owned {name} service cleanly.', file=sys.stderr)
                    rvc = sys.modules.get('rvc_manager')
                    if rvc is not None:
                        await asyncio.to_thread(rvc.stop_rvc_service)

    @module.app.get('/api/unity/status')
    async def service_status():
        return {'services_started': service_context is not None, 'mode': mode,
                'tracking_only': getattr(module.app.state, 'tracking_only', False)}

    @module.app.get('/api/unity/chat-history')
    async def chat_history(limit: int = 20):
        """Return the persisted dialogue tail for the desktop chat transcript.

        Only user/assistant text is exposed. System prompts, tool payloads and
        image data stay inside the backend; the native client never needs them.
        """
        language_model = getattr(module, 'llm', None)
        if language_model is None:
            return {'messages': [], 'ready': False}
        try:
            limit = max(1, min(int(limit), 40))
            with language_model._lock:
                items = language_model._dialogue_tail()[-limit:]
        except Exception:
            return {'messages': [], 'ready': False}
        return {'messages': [
            {'role': item['role'], 'text': item['content'][:4000]}
            for item in items
            if item.get('role') in ('user', 'assistant') and isinstance(item.get('content'), str)
        ]}

    camera_driver_lock = asyncio.Lock()

    @module.app.get('/api/unity/camera-driver')
    async def camera_driver_status():
        from sakura_camera_native import CAMERA_NAME, DRIVER_DLL, driver_installed
        return {'installed': driver_installed(), 'available': sys.platform == 'win32' and DRIVER_DLL.is_file(),
                'device': CAMERA_NAME}

    @module.app.post('/api/unity/camera-driver')
    async def manage_camera_driver(request: Request, payload: dict):
        from local_api_security import desktop_access_allowed
        from sakura_camera_native import install_driver, uninstall_driver
        if not desktop_access_allowed(request):
            return JSONResponse({'error': 'Use the Sakura desktop window.'}, 403)
        action = payload.get('action')
        if action not in ('install', 'remove'):
            return JSONResponse({'error': 'Choose install or remove.'}, 400)
        async with camera_driver_lock:
            try:
                return await asyncio.to_thread(install_driver if action == 'install' else uninstall_driver)
            except (OSError, RuntimeError) as error:
                return JSONResponse({'error': str(error)}, 409)

    @module.app.post('/api/unity/mode')
    async def set_mode(payload: dict):
        nonlocal mode, revision, screen_enabled, game_enabled, translation_enabled, translation_engine
        requested, sequence = payload.get('mode'), payload.get('revision')
        if requested not in ('Companion', 'VTuber', 'Agent') or type(sequence) is not int or sequence < 1:
            return JSONResponse({'error': 'Choose a valid mode and revision.'}, 400)
        if getattr(module, 'EDITION', 'companion') == 'vtuber' and requested != 'VTuber':
            return JSONResponse({'error': 'The standalone VTuber edition supports tracking mode only.'}, 409)
        async with service_lock:
            if sequence <= revision:
                return {'ok': True, 'mode': mode, 'stale': True}
            if (requested == mode and service_context is not None
                    and getattr(module.app.state, 'tracking_only', False) == (requested == 'VTuber')):
                revision = sequence
                return {'ok': True, 'mode': mode, 'tracking_only': mode == 'VTuber'}
            revision = sequence
            if service_context is not None:
                result = await module.set_tracking_mode({'enabled': requested == 'VTuber'})
                if getattr(result, 'status_code', 200) >= 400:
                    return result
            else:
                module.app.state.tracking_only = requested == 'VTuber'
                module.app.state.ai_unloaded = requested == 'VTuber'
            mode = requested
            if requested != 'Companion' and meetings is not None:
                meetings.stop()
            if requested != 'Companion':
                screen_enabled = game_enabled = translation_enabled = False
                translation_engine = None
                translation_frames.reset()
            return {'ok': True, 'mode': mode, 'tracking_only': requested == 'VTuber'}

    @module.app.post('/api/unity/screen')
    async def set_screen(payload: dict):
        nonlocal screen_enabled, game_enabled
        if mode != 'Companion':
            return JSONResponse({'error': 'Screen sharing is available in Companion mode.'}, 409)
        if any(key in payload and type(payload[key]) is not bool for key in ('enabled', 'auto_game')):
            return JSONResponse({'error': 'Use an on/off value.'}, 400)
        screen_enabled = payload.get('enabled', screen_enabled)
        game_enabled = payload.get('auto_game', game_enabled)
        return {'enabled': screen_enabled, 'auto_game': game_enabled}

    @module.app.post('/api/unity/screen/translation')
    async def set_translation(payload: dict):
        nonlocal translation_enabled, translation_revision, translation_engine
        from personal_features import features
        enabled, requested = payload.get('enabled'), payload.get('revision')
        if type(enabled) is not bool or type(requested) is not int or requested < 1:
            return JSONResponse({'error': 'Choose a valid translation state.'}, 400)
        if enabled and (mode != 'Companion' or getattr(module, 'EDITION', 'companion') != 'companion' or features().guest()):
            return JSONResponse({'error': 'Screen translation requires Companion mode.'}, 409)
        if requested >= translation_revision:
            translation_revision = requested
            translation_enabled = enabled
            translation_engine = None
            translation_frames.reset()
        return {'enabled':translation_enabled}

    @module.app.get('/api/unity/screen/translation')
    async def translate_view():
        nonlocal translation_engine
        import time
        from personal_features import features
        if mode != 'Companion' or not translation_enabled or features().guest():
            return JSONResponse({'error':'Turn on screen translation in Companion first.'}, 409)
        if translation_lock.locked():
            return {'state':'translating'}
        async with translation_lock:
            active_revision = translation_revision
            def current():
                return translation_enabled and mode == 'Companion' and active_revision == translation_revision
            frame = await asyncio.to_thread(translation_capture)
            if not current():
                return {'state':'stopped'}
            if frame is None:
                return JSONResponse({'error':'Sakura could not capture the primary display.'}, 503)
            signature = frame.convert('L').resize((64, 64)).tobytes()
            state = translation_frames.observe(signature, time.monotonic())
            if state != 'translate':
                return {'state':state}
            vision = translation_engine
            if vision is None:
                vision = await asyncio.to_thread(module.resolve_translation_engine)
                if not current():
                    return {'state':'stopped'}
                if vision is None:
                    return JSONResponse({'error':module.TRANSLATION_SETUP}, 503)
                translation_engine = vision
            try:
                translated = await asyncio.to_thread(vision.translate_screen, encode_desktop_image(frame))
            except Exception:
                return JSONResponse({'error':'The selected vision model could not translate this view.'}, 502)
            if not current():
                return {'state':'stopped'}
            if not isinstance(translated, str) or not translated.strip():
                return JSONResponse({'error':'The vision model returned an empty translation.'}, 502)
            latest = await asyncio.to_thread(translation_capture)
            if not current():
                return {'state':'stopped'}
            if latest is None or not TranslationFrames.similar(signature, latest.convert('L').resize((64, 64)).tobytes()):
                return {'state':'settling'}
            translation_frames.translated(signature)
            return {'state':'translated','text':translated.strip()[:9000]}

    @module.app.post('/api/unity/wake/{action}')
    async def offline_wake(action: str, payload: dict):
        nonlocal wake_service
        import wave
        if mode != 'Companion':
            return JSONResponse({'error': 'Offline wake is available in Companion mode only.'}, 409)
        if action not in ('state', 'install', 'check'):
            return JSONResponse({'error': 'Unknown wake action.'}, 400)
        try:
            if wake_service is None:
                from unity_wake import UnityWake
                wake_service = UnityWake(source or Path.cwd())
            if action == 'state':
                return wake_service.state()
            if action == 'install':
                return await asyncio.to_thread(wake_service.install)
            import base64
            encoded = payload.get('audio')
            if not isinstance(encoded, str) or len(encoded) > 2_000_000:
                raise ValueError('Wake audio exceeds its size limit.')
            content = base64.b64decode(encoded, validate=True)
            phrase = module.get_settings().get('wake_word', 'hey sakura')
            result = await asyncio.to_thread(wake_service.check, content, phrase)
            if mode != 'Companion':
                return JSONResponse({'error': 'Mode changed during wake detection.'}, 409)
            return result
        except (ValueError, OSError, RuntimeError, wave.Error, EOFError) as error:
            return JSONResponse({'error': str(error)}, 400)

    @module.app.get('/api/unity/screen/snapshot')
    async def screen_snapshot():
        if mode != 'Companion' or not screen_enabled:
            return JSONResponse({'error': 'Enable screen sharing in Companion mode first.'}, 409)
        image = await asyncio.to_thread(capture_desktop)
        if mode != 'Companion' or not screen_enabled:
            return JSONResponse({'error': 'Screen sharing was stopped.'}, 409)
        return {'image': image}

    @module.app.get('/api/unity/game-status')
    async def game_status():
        nonlocal tracked_game
        if mode != 'Companion' or not game_enabled:
            return JSONResponse({'error': 'Enable automatic game detection in Companion mode first.'}, 409)
        from game_detection import game_session
        result = await asyncio.to_thread(game_session, tracked_game)
        tracked_game = result if result.get('detected') else None
        if sys.platform == 'win32':
            try:
                from hardware_metrics import sample_windows
                result['gpus'] = (await asyncio.to_thread(sample_windows)).get('gpus', [])
            except (OSError, RuntimeError, AttributeError):
                result['gpus'] = []
        if mode != 'Companion' or not game_enabled:
            return JSONResponse({'error': 'Automatic game detection was stopped.'}, 409)
        return result

    @module.app.post('/api/unity/game-vram/confirm')
    async def confirm_vram_close(payload: dict):
        if mode != 'Companion' or not game_enabled:
            return JSONResponse({'error': 'Automatic game detection is not active.'}, 409)
        adapter = payload.get('adapter')
        if not isinstance(adapter, str) or not adapter or len(adapter) > 300:
            return JSONResponse({'error': 'Choose the measured rendering adapter.'}, 400)
        if module.get_settings().get('game_vram_auto_close_enabled') is False:
            return JSONResponse({'error': 'Automatic closing is disabled.'}, 409)
        game = await game_status()
        if not isinstance(game, dict) or not game.get('detected'):
            return JSONResponse({'error': 'No running game was confirmed.'}, 409)
        from game_vram_guard import critical_adapter
        if mode != 'Companion' or not game_enabled or module.get_settings().get('game_vram_auto_close_enabled') is False or not critical_adapter(game.get('gpus', []), adapter):
            return JSONResponse({'error': 'Fresh measurements no longer show critical VRAM pressure.'}, 409)
        return {'ok': True}

    @module.app.get('/api/unity/library-preview/{identifier}')
    async def library_preview(identifier: str, request: Request):
        from starlette.responses import Response
        import re
        if not re.fullmatch(r'[a-zA-Z0-9_-]{1,100}', identifier):
            return JSONResponse({'error': 'Choose a model from the library.'}, 400)
        route = next((route for route in module.app.routes if getattr(route, 'path', '') == '/api/model-library/models/{identifier}/preview'), None)
        if route is None:
            return JSONResponse({'error': 'Model previews are unavailable.'}, 404)
        result = await route.endpoint(identifier, request)
        if result.status_code != 200:
            return result
        try:
            sheet, frames, columns = await asyncio.to_thread(preview_sheet, result.body)
        except (OSError, ValueError):
            return JSONResponse({'error': 'The model preview could not be decoded.'}, 400)
        return Response(sheet, media_type='image/png', headers={
            'Cache-Control': 'private, no-store', 'X-Content-Type-Options': 'nosniff',
            'X-Sakura-Preview-Frames': str(frames), 'X-Sakura-Preview-Columns': str(columns)})

    @module.app.post('/api/unity/start-services')
    async def start_services():
        nonlocal service_context
        async with service_lock:
            if mode == 'VTuber':
                return JSONResponse({'error': 'AI conversation stays off in VTuber mode.'}, 409)
            if service_context is None:
                candidate = original_lifetime(module.app)
                # Reuse the saved provider without inheriting the reference app's last tracking-only session.
                previous = os.environ.get('SAKURA_START_MODE')
                os.environ['SAKURA_START_MODE'] = 'agent'
                try:
                    await candidate.__aenter__()
                finally:
                    if previous is None:
                        os.environ.pop('SAKURA_START_MODE', None)
                    else:
                        os.environ['SAKURA_START_MODE'] = previous
                service_context = candidate
        return {'ok': True}

    @module.app.post('/api/unity/start-voice')
    async def start_voice():
        async with service_lock:
            if mode != 'VTuber':
                return JSONResponse({'error': 'Use normal conversation voice controls in Companion mode.'}, 409)
            if getattr(module, 'tts', None) is None:
                from tts import TextToSpeech
                cfg = module.get_settings()
                voice = TextToSpeech()
                voice.set_voice_preset(cfg.get('selected_voice', 'kokoro_af_heart'), cfg.get('tts_pitch'), cfg.get('tts_rate'))
                if cfg.get('selected_voice', '').startswith('rvc_') and cfg.get('rvc_model'):
                    voice.set_rvc_model(str(module.BASE_DIR / cfg['rvc_model']),
                                        str(module.BASE_DIR / cfg['rvc_index']) if cfg.get('rvc_index') else None,
                                        pitch=cfg.get('rvc_pitch', 0), index_rate=cfg.get('rvc_index_rate', .75))
                module.tts = voice
            if getattr(module, 'stt_loader', None) is None:
                def load_stt():
                    from stt import SpeechToText
                    module.stt = SpeechToText()
                module.stt_loader = load_stt
            return {'ok': True}

    def meeting_service():
        nonlocal meetings
        if meetings is None:
            from unity_meetings import Meetings
            from functools import partial
            from screen_audio import capture
            meetings = Meetings(Path(module.BASE_DIR) / 'meeting-notes', partial(capture, keep_partial=True),
                                lambda audio: module.stt.transcribe(audio))
        return meetings

    @module.app.get('/api/unity/meetings')
    async def meeting_status(request: Request, q: str = ''):
        from local_api_security import desktop_access_allowed
        if not desktop_access_allowed(request):
            return JSONResponse({'error': 'Open meeting notes from Sakura on this PC.'}, 403)
        if mode != 'Companion':
            return JSONResponse({'error': 'Meeting notes are available in Companion mode.'}, 409)
        service = meeting_service()
        result = service.status()
        result['files'] = await asyncio.to_thread(service.library, q[:160])
        return result

    @module.app.get('/api/unity/meetings/{name}')
    async def meeting_read(name: str, request: Request):
        from local_api_security import desktop_access_allowed
        if not desktop_access_allowed(request):
            return JSONResponse({'error': 'Open meeting notes from Sakura on this PC.'}, 403)
        if mode != 'Companion':
            return JSONResponse({'error': 'Meeting notes are available in Companion mode.'}, 409)
        try:
            return await asyncio.to_thread(meeting_service().read, name)
        except (OSError, ValueError):
            return JSONResponse({'error': 'Meeting transcript is unavailable.'}, 404)

    @module.app.post('/api/unity/meetings')
    async def meeting_control(payload: dict, request: Request):
        from local_api_security import desktop_access_allowed
        if not desktop_access_allowed(request):
            return JSONResponse({'error': 'Control the recording from Sakura on this PC.'}, 403)
        if mode != 'Companion':
            return JSONResponse({'error': 'Meeting notes are available in Companion mode.'}, 409)
        action = payload.get('action')
        if action == 'stop':
            service = meeting_service()
            service.stop()
            return service.status()
        if action != 'start' or type(payload.get('system')) is not bool or type(payload.get('microphone')) is not bool:
            return JSONResponse({'error': 'Choose audio sources before starting.'}, 400)
        if not payload['system'] and not payload['microphone']:
            return JSONResponse({'error': 'Select at least one audio source.'}, 400)
        service = meeting_service()
        from screen_audio import sources
        try:
            devices = await asyncio.to_thread(sources)
        except Exception:
            return JSONResponse({'error': 'Windows audio devices are unavailable.'}, 503)
        selected = [('default-output', 'Computer audio')] if payload['system'] else []
        if payload['microphone']:
            microphone = payload.get('device')
            inputs = [device['id'] for device in devices if device.get('kind') == 'input']
            if not microphone:
                microphone = next(iter(inputs), None)
            if not microphone or microphone not in inputs:
                return JSONResponse({'error': 'Select an available microphone.'}, 400)
            selected.append((microphone, 'Microphone'))
        async with service_lock:
            if mode != 'Companion':
                return JSONResponse({'error': 'Meeting notes are available in Companion mode.'}, 409)
            if service.status()['state'] != 'idle':
                return JSONResponse({'error': 'A meeting is already active or finishing.'}, 409)
            # Share Whisper startup with the live microphone.
            if getattr(module, 'stt', None) is None:
                task = getattr(module, 'stt_task', None)
                loader = getattr(module, 'stt_loader', None)
                if loader is None:
                    def loader():
                        from stt import SpeechToText
                        module.stt = SpeechToText()
                if task is None or task.done():
                    task = module.stt_task = asyncio.create_task(asyncio.to_thread(loader))
                if task is not None:
                    try:
                        await asyncio.shield(task)
                    except Exception:
                        return JSONResponse({'error': 'Could not load the local speech model.'}, 503)
            if getattr(module, 'stt', None) is None:
                return JSONResponse({'error': 'Speech recognition is unavailable. Check the local speech model.'}, 503)
            try:
                service.start(selected)
            except (OSError, ValueError) as error:
                return JSONResponse({'error': str(error)}, 409)
        return service.status()

    module.app.router.lifespan_context = lifetime


class TranslationFrames:
    """Wait for a settled viewport and suppress duplicate model requests."""
    def __init__(self):
        self.reset()

    def reset(self):
        self.candidate = self.previous = None
        self.changed_at = 0.0

    @staticmethod
    def similar(first, second):
        if first is None or second is None or len(first) != len(second):
            return False
        return sum(abs(left - right) > 12 for left, right in zip(first, second)) < len(first) * .012

    def observe(self, signature, now):
        if not self.similar(self.candidate, signature):
            self.candidate, self.changed_at = signature, now
            return "settling"
        if self.similar(self.previous, signature):
            return "unchanged"
        return "translate" if now - self.changed_at >= .55 else "settling"

    def translated(self, signature):
        self.previous = signature


def hide_companion_in_capture(image, process_id):
    """Mask Sakura's visible window so the result panel cannot retrigger translation."""
    import ctypes
    from ctypes import wintypes
    from PIL import ImageDraw
    user = ctypes.WinDLL('user32', use_last_error=True)
    callback = ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
    user.EnumWindows.argtypes = [callback, wintypes.LPARAM]
    user.GetWindowThreadProcessId.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.DWORD)]
    user.GetWindowRect.argtypes = [wintypes.HWND, ctypes.POINTER(wintypes.RECT)]
    user.IsWindowVisible.argtypes = user.IsIconic.argtypes = [wintypes.HWND]
    awareness = user.SetThreadDpiAwarenessContext
    awareness.argtypes = [wintypes.HANDLE]
    awareness.restype = wintypes.HANDLE
    old_context = awareness(ctypes.c_void_p(-4))
    draw = ImageDraw.Draw(image)

    @callback
    def mask(hwnd, _):
        pid = wintypes.DWORD()
        user.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
        if pid.value == process_id and user.IsWindowVisible(hwnd) and not user.IsIconic(hwnd):
            bounds = wintypes.RECT()
            if user.GetWindowRect(hwnd, ctypes.byref(bounds)):
                if bounds.right > 0 and bounds.bottom > 0 and bounds.left < image.width and bounds.top < image.height:
                    draw.rectangle((max(0, bounds.left), max(0, bounds.top),
                                    min(image.width, bounds.right), min(image.height, bounds.bottom)), fill=(0, 0, 0))
        return True

    try:
        user.EnumWindows(mask, 0)
    finally:
        if old_context:
            awareness(old_context)


def encode_desktop_image(image, quality=87):
    import base64
    import io
    output = io.BytesIO()
    image.save(output, format='JPEG', quality=quality)
    return base64.b64encode(output.getvalue()).decode('ascii')


def translation_capture():
    from PIL import ImageGrab
    try:
        image = ImageGrab.grab().convert('RGB')
        if sys.platform == 'win32':
            hide_companion_in_capture(image, os.getppid())
        image.thumbnail((1920, 1600))
        return image
    except OSError:
        return None


def capture_desktop():
    """Same bounded primary-display capture as the reference DesktopAPI."""
    from PIL import ImageGrab
    try:
        image = ImageGrab.grab().convert('RGB')
        image.thumbnail((1600, 1200))
        return encode_desktop_image(image, quality=82)
    except OSError:
        return None


def preview_sheet(content):
    import io
    from PIL import Image
    if len(content) > 8_000_000 or content[:4] != b'RIFF' or content[8:12] != b'WEBP':
        raise ValueError('Choose a published WebP preview.')
    with Image.open(io.BytesIO(content)) as image:
        if image.width > 4096 or image.height > 4096 or image.n_frames > 600:
            raise ValueError('The model preview exceeds its size limit.')
        frames = min(24, image.n_frames)
        columns = min(6, frames)
        sheet = Image.new('RGBA', (columns * 160, ((frames + columns - 1) // columns) * 160))
        for index in range(frames):
            image.seek(index * image.n_frames // frames)
            tile = image.convert('RGBA')
            tile.thumbnail((160, 160))
            sheet.paste(tile, ((index % columns) * 160 + (160 - tile.width) // 2,
                               (index // columns) * 160 + (160 - tile.height) // 2))
        output = io.BytesIO()
        sheet.save(output, format='PNG')
        return output.getvalue(), frames, columns


def _prime_private_runtime(source):
    """Overlap private server discovery with imports. Never load weights here."""
    try:
        cache = Path(os.environ['LOCALAPPDATA']) / 'SakuraFastCache' / 'models'
        settings = json.loads((source / 'settings.json').read_text(encoding='utf8'))
        if (not isinstance(settings, dict) or settings.get('llm_provider') != 'ollama'
                or settings.get('vtuber_tracking_only')
                or not str(settings.get('ollama_model', '')).startswith('qwen3-vl:')
                or Path(settings.get('ollama_models_folder') or '') != cache):
            return
        from ollama_runtime import server_for_folder
        server_for_folder(str(cache))
    except (OSError, KeyError, TypeError, ValueError, RuntimeError, ImportError):
        # The normal service startup retries and reports failures.
        return


def serve(source, edition='companion'):
    # Leave source, model paths and mutable profiles in their installed locations.
    # CPython checks bytecode against source timestamps before reusing it.
    if (edition == 'companion' and os.name == 'nt' and os.getenv('LOCALAPPDATA')
            and (source / 'use-ssd-cache.flag').is_file()):
        sys.pycache_prefix = str(Path(os.environ['LOCALAPPDATA']) / 'SakuraFastCache' / 'pycache')
    # Resolve the worker beside this bridge before the backend can shadow it.
    from unity_tracking_api import install as install_tracking
    os.environ['SAKURA_DESKTOP'] = '1'
    sys.path.insert(0, str(source))
    os.chdir(source)
    if (edition == 'companion' and os.name == 'nt' and (source / 'use-ssd-cache.flag').is_file()
            and os.environ.get('SAKURA_VTUBER_INSTANCE') != '1'):
        threading.Thread(target=_prime_private_runtime, args=(source,), daemon=True).start()
    if edition == 'vtuber':
        import product
        product.EDITION = 'vtuber'
        product.DISPLAY_NAME = 'Sakura VTuber'
    # Bind before publishing the address so another process cannot take this port.
    sock = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
    sock.bind(('127.0.0.1', 0))
    sock.listen(128)
    sock.set_inheritable(False)
    if edition == 'companion':
        from unity_knowledge import install as install_knowledge
        install_knowledge()
    import app
    import gui_server
    import local_api_security
    import uvicorn
    # Kokoro loads its native engine on first use. Import those modules here, on
    # the main thread, so the first spoken reply never has to load them lazily
    # from a worker thread while the services are running.
    try:
        import numpy
        import onnxruntime
    except ImportError:
        pass
    gui_server.port = sock.getsockname()[1]
    app._unity_linked_texture_model = lambda relative: texture_model(source, relative)
    install_unity_lifecycle(app, source)
    install_tracking(app.app, source)
    from unity_obs_api import install as install_obs
    install_obs(app.app, app.BASE_DIR, app._started_locally)
    if sys.platform == 'win32':
        import agent_computer_use
        def focus_from_player(handle):
            print('SAKURA_FOCUS ' + json.dumps({'handle': handle, 'expires': int(time.time() * 1000) + 850}),
                  flush=True)
        agent_computer_use._unity_focus_request = focus_from_player
    print('SAKURA_BRIDGE ' + json.dumps({'port': gui_server.port, 'pid': os.getpid(),
          'token': local_api_security.DESKTOP_TOKEN}), flush=True)
    server = uvicorn.Server(uvicorn.Config(app.app, log_level='warning', access_log=False))
    def watch_parent():
        sys.stdin.read()
        server.should_exit = True
    threading.Thread(target=watch_parent, daemon=True).start()
    server.run(sockets=[sock])


def texture_model(source, relative):
    if not isinstance(relative, str) or not relative or len(relative) > 2048:
        raise ValueError('Choose an imported character first.')
    for prefix, kind, extension in (
        (LINKED_PMX_PREFIX, 'pmx', '.pmx'),
        (LINKED_LIVE2D_PREFIX, 'live2d', '.model3.json'),
    ):
        if not relative.startswith(prefix):
            continue
        root = linked_library(source, kind)
        path = Path(relative[len(prefix):])
        if (root is None or path.anchor or '..' in path.parts or not path.name.lower().endswith(extension)
                or (kind == 'live2d' and path.parts[0].casefold() == 'items')):
            raise ValueError('Choose an existing character in the linked library.')
        model = root / path
        if model.resolve() != model or not model.is_file():
            raise ValueError('Choose an existing character in the linked library.')
        return model
    root = (source / 'models').resolve()
    path = Path(relative)
    if path.anchor or '..' in path.parts:
        raise ValueError('Choose an existing character inside the models folder.')
    model = (root / path).resolve()
    if not model.is_relative_to(root) or not model.is_file() or not (
        model.suffix.lower() in ('.pmx', '.vrm') or model.name.lower().endswith('.model3.json')
    ):
        raise ValueError('Choose an existing character inside the models folder.')
    return model


def pick_visual_asset(video=False):
    import tkinter
    from tkinter import filedialog
    window = tkinter.Tk()
    window.withdraw()
    window.attributes('-topmost', True)
    try:
        selected = filedialog.askopenfilename(title='Choose stage video' if video else 'Choose image', parent=window,
            filetypes=[('Video', '*.mp4 *.webm *.mov')] if video else [('Images', '*.png *.jpg *.jpeg *.bmp *.tga *.webp *.dds *.sph *.spa')])
    finally:
        window.destroy()
    if not selected:
        return {'cancelled': True}
    if selected.startswith(('\\\\', '//')):
        raise ValueError('Choose a file stored on this PC.')
    file = Path(selected).resolve()
    if not file.is_file() or str(file).startswith('\\\\'):
        raise ValueError('Choose a file stored on this PC.')
    if video:
        if file.suffix.lower() not in ('.mp4', '.webm', '.mov') or file.stat().st_size > 2 * 1024**3:
            raise ValueError('Choose an MP4, WebM or MOV video under 2 GB.')
        return {'path': str(file), 'name': file.name}
    from PIL import Image
    import base64
    import io
    if file.stat().st_size > 64 * 1024 * 1024:
        raise ValueError('Image exceeds 64 MB.')
    with Image.open(file) as image:
        if image.width * image.height > 16777216:
            raise ValueError('Image exceeds 16 megapixels.')
        encoded = io.BytesIO()
        image.convert('RGBA').save(encoded, format='PNG')
    if encoded.tell() > 16 * 1024 * 1024:
        raise ValueError('Choose an image that encodes to a PNG under 16 MB.')
    return {'image': base64.b64encode(encoded.getvalue()).decode('ascii'), 'name': file.name}


def pmx_tool(source, tool, payload):
    """Explicit native UI actions; never run a shell or load AI services."""
    sys.path.insert(0, str(source))
    if tool in ('appearance-import', 'chat-attachment'):
        import tkinter
        from tkinter import filedialog
        window = tkinter.Tk()
        window.withdraw()
        window.attributes('-topmost', True)
        try:
            selected = filedialog.askopenfilename(title='Attach a file to chat' if tool == 'chat-attachment' else 'Import Sakura appearance settings', parent=window,
                filetypes=[('Chat documents and images', '*.txt *.md *.csv *.json *.log *.py *.js *.html *.xml *.yaml *.yml *.pdf *.docx *.png *.jpg *.jpeg *.webp')] if tool == 'chat-attachment' else [('Sakura appearance package', '*.sakura-appearance.json'), ('JSON files', '*.json')])
        finally:
            window.destroy()
        if not selected:
            return {'cancelled': True}
        if selected.startswith(('\\\\', '//')):
            raise ValueError('Choose a file stored on this PC.')
        package = Path(selected).resolve()
        if tool == 'chat-attachment':
            if str(package).startswith('\\\\') or not package.is_file() or not 0 < package.stat().st_size <= 10 * 1024 * 1024:
                raise ValueError('Choose a non-empty local file of up to 10 MB.')
            return {'path': str(package)}
        if str(package).startswith('\\\\') or not package.is_file() or package.suffix.lower() != '.json':
            raise ValueError('Choose a local Sakura appearance JSON file.')
        if package.stat().st_size > 64 * 1024 * 1024:
            raise ValueError('Appearance package exceeds 64 MB.')
        return {'path': str(package)}
    if tool in ('backdrop-image', 'backdrop-video'):
        return pick_visual_asset(tool == 'backdrop-video')
    if tool == 'texture':
        texture_model(source, payload.get('model'))
        return pick_visual_asset()
    from pmx_editor import model_file, open_model
    relative = payload.get('model')
    options = {}
    if tool in ('editor', 'mmd') and isinstance(relative, str) and relative.startswith(LINKED_PMX_PREFIX):
        library = linked_pmx_library(source)
        if library is None:
            raise ValueError('Reconnect the linked PMX library drive and try again.')
        relative = relative[len(LINKED_PMX_PREFIX):]
        link_path = Path(relative)
        file = library / link_path
        if link_path.anchor or '..' in link_path.parts or file.suffix.lower() != '.pmx' or file.resolve() != file or not file.is_file():
            raise ValueError('Choose an existing PMX file inside the linked library.')
        options['model_root'] = library
    else:
        model_file(relative)
    settings = json.loads((source / 'settings.json').read_text(encoding='utf-8-sig'))
    if tool == 'editor':
        return open_model(relative, settings.get('pmx_editor_path'), **options)
    if tool == 'mmd':
        from mmd_launcher import open_mmd
        return open_mmd(settings.get('mmd_path'), relative, **options)
    if tool == 'reference':
        from pmx_appearance_reference import capture_reference
        return capture_reference(relative, payload.get('direction', [0, 0, 1]), settings.get('pmx_editor_path'))
    raise ValueError('Unsupported PMX tool.')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--source', required=True)
    parser.add_argument('--serve', action='store_true')
    parser.add_argument('--catalog-progress', action='store_true')
    parser.add_argument('--catalog-preview', action='store_true')
    parser.add_argument('--edition', choices=('companion', 'vtuber'), default='companion')
    parser.add_argument('--import-format', choices=('pmx', 'vrm', 'live2d'))
    parser.add_argument('--package')
    parser.add_argument('--import-scenery', choices=('stage', 'prop'))
    parser.add_argument('--pmx-tool', choices=('editor', 'mmd', 'reference', 'texture', 'backdrop-image', 'backdrop-video', 'appearance-import', 'chat-attachment'))
    args = parser.parse_args()
    try:
        source = validate_source(args.source)
        if args.pmx_tool:
            payload = json.loads(sys.stdin.buffer.readline(16385))
            if not isinstance(payload, dict):
                raise ValueError('Invalid PMX request.')
            print(json.dumps(pmx_tool(source, args.pmx_tool, payload), ensure_ascii=True), flush=True)
        elif args.import_scenery:
            selection = json.loads(sys.stdin.buffer.readline(32769))
            if not isinstance(selection, str) or not Path(selection).is_absolute() or not Path(selection).is_dir():
                raise ValueError('Choose the complete PMX asset folder.')
            print(json.dumps(import_selected(source, 'pmx', selection, args.import_scenery)), flush=True)
        elif args.import_format:
            print(json.dumps(import_selected(source, args.import_format, args.package), ensure_ascii=True), flush=True)
        elif args.serve:
            serve(source, args.edition)
        else:
            next_report = 0.0

            def report_progress():
                nonlocal next_report
                now = time.monotonic()
                if now >= next_report:
                    print('CATALOG_PROGRESS', file=sys.stderr, flush=True)
                    next_report = now + 1.0

            progress = report_progress if args.catalog_progress else None
            if progress is not None:
                progress()
            def preview(items):
                # One bounded first page, then a single authoritative list on stdout.
                if len(items) <= 64:
                    line = json.dumps({'items': items}, ensure_ascii=True)
                    if len(line) <= 65536:
                        print('CATALOG_PREVIEW ' + line, file=sys.stderr, flush=True)

            items = read_catalog(source, progress, preview if args.catalog_preview else None)
            print(json.dumps({'items': items}, ensure_ascii=True), flush=True)
    except (OSError, ValueError, RuntimeError) as error:
        print(json.dumps({'error': str(error)}), flush=True)
        return 1
    return 0


def renderer_fault(code):
    # Native access violation, illegal instruction, stack overflow, heap corruption,
    # fail-fast or unhandled managed exception. Do not fight ordinary user exits.
    return code in {0xC0000005, 0xC000001D, 0xC00000FD, 0xC0000374, 0xC0000409, 0xE0434352}


def watch_renderer():
    """Watch only our own Companion parent and reopen once without its saved avatar."""
    import ctypes as c
    import subprocess
    kernel = c.WinDLL('kernel32', use_last_error=True)
    kernel.OpenProcess.restype = c.c_void_p
    handle = c.c_void_p(kernel.OpenProcess(0x101000, False, os.getppid()))
    if not handle:
        return
    try:
        exe = Path(__file__).resolve().parents[1] / 'Sakura Companion.exe'
        name = c.create_unicode_buffer(32768)
        size = c.c_uint(len(name))
        if not kernel.QueryFullProcessImageNameW(handle, 0, name, c.byref(size)) or Path(name.value) != exe:
            return
        if kernel.WaitForSingleObject(handle, -1) != 0:
            return
        status = c.c_uint()
        if kernel.GetExitCodeProcess(handle, c.byref(status)) and renderer_fault(status.value):
            subprocess.Popen([str(exe), '--sakura-renderer-recovery', '-force-d3d11'], cwd=exe.parent)
    finally:
        kernel.CloseHandle(handle)


if __name__ == '__main__' and sys.platform == 'win32' and sys.argv[1:] == ['--watch-renderer']:
    watch_renderer()
    raise SystemExit(0)


if __name__ == '__main__':
    raise SystemExit(main())
