"""Local meeting transcripts using Sakura's existing capture and speech modules."""
from datetime import datetime, timezone
from pathlib import Path
import queue
import re
import threading
import time
from uuid import uuid4


class Meetings:
    def __init__(self, root, capture, transcribe):
        self.root = Path(root)
        self.capture = capture
        self.transcribe = transcribe
        self.lock = threading.Lock()
        self.stop_event = threading.Event()
        self.thread = None
        self.path = None
        self.lines = []
        self.state = 'idle'
        self.warning = ''
        self.started = 0

    def start(self, selected):
        with self.lock:
            if self.thread and self.thread.is_alive():
                raise ValueError('A meeting is already active or finishing.')
            self.root.mkdir(parents=True, exist_ok=True)
            stamp = datetime.now(timezone.utc).strftime('%Y%m%d-%H%M%S')
            self.path = self.root / f'{stamp}-{uuid4().hex[:8]}.md'
            self.path.write_text('# Meeting · ' + stamp + ' UTC\n\n', encoding='utf-8')
            self.lines = []
            self.warning = ''
            self.state = 'recording'
            self.started = time.monotonic()
            self.stop_event = threading.Event()
            self.thread = threading.Thread(target=self._run, args=(tuple(selected),), daemon=True)
            self.thread.start()

    def stop(self):
        with self.lock:
            if self.state == 'recording':
                self.state = 'finishing'
                self.stop_event.set()

    def _run(self, selected):
        from concurrent.futures import ThreadPoolExecutor
        pending = queue.Queue(maxsize=16)

        def warn(message):
            with self.lock:
                self.warning = message

        def recognize():
            while True:
                entry = pending.get()
                if entry is None:
                    return
                elapsed, label, samples = entry
                try:
                    transcript = ' '.join(self.transcribe(samples).split())[:4000]
                    if not transcript:
                        continue
                    line = f'[{elapsed // 60:02d}:{elapsed % 60:02d}] {label}: {transcript}'
                    with self.path.open('a', encoding='utf-8') as archive:
                        archive.write(line + '\n\n')
                    with self.lock:
                        self.lines.append(line)
                        if len(self.lines) > 150:
                            self.lines.pop(0)
                except Exception:
                    warn('A segment could not be transcribed or saved.')

        worker = threading.Thread(target=recognize, daemon=True)
        worker.start()
        try:
            with ThreadPoolExecutor(max_workers=len(selected)) as pool:
                while not self.stop_event.is_set() and time.monotonic() - self.started < 4 * 3600:
                    elapsed = int(time.monotonic() - self.started)
                    recordings = [(label, pool.submit(self.capture, source, self.stop_event, lambda: False))
                                  for source, label in selected]
                    successful = 0
                    for label, result in recordings:
                        try:
                            samples = result.result()
                            successful += 1
                            if len(samples) and max(abs(float(sample)) for sample in samples[::8]) > .01:
                                pending.put_nowait((elapsed, label, samples))
                        except queue.Full:
                            warn('Transcription fell behind. Some segments were skipped.')
                        except Exception:
                            warn(f'{label} could not be captured. Check the selected audio device.')
                    if not successful:
                        break
        finally:
            with self.lock:
                self.state = 'finishing'
            pending.put(None)
            worker.join()
            with self.lock:
                self.state = 'idle'

    def status(self):
        with self.lock:
            return {'state': self.state, 'warning': self.warning, 'lines': list(self.lines),
                    'file': self.path.name if self.path else ''}

    def library(self, query):
        query = query.casefold()
        matches = []
        for path in sorted(self.root.glob('*.md'), reverse=True):
            if path.is_symlink() or not self.valid_name(path.name):
                continue
            try:
                if query and query not in path.name.casefold():
                    with path.open(encoding='utf-8') as notes:
                        if not any(query in line.casefold() for line in notes):
                            continue
                matches.append(path.name)
            except (OSError, UnicodeError):
                continue
            if len(matches) == 50:
                break
        return matches

    @staticmethod
    def valid_name(name):
        return bool(re.fullmatch(r'\d{8}-\d{6}-[a-f0-9]{8}\.md', name))

    def read(self, name):
        if not self.valid_name(name):
            raise ValueError('Choose a saved meeting transcript.')
        path = self.root / name
        if path.is_symlink() or not path.is_file():
            raise ValueError('Meeting transcript is unavailable.')
        # Stream the archive so viewing a long session has a fixed memory cost.
        from collections import deque
        with path.open(encoding='utf-8') as notes:
            recent = deque(maxlen=300)
            actions = deque(maxlen=20)
            for line in notes:
                recent.append(line.strip())
                if re.search(r'\b(?:action item|follow up|I will|we need to|next step)\b', line, re.I):
                    actions.append(line.strip())
        return {'lines': [line for line in recent if line], 'action_candidates': list(actions)}
