"""Windows-only single run lease and process ownership."""
import ctypes as ct
from ctypes import wintypes as w
import json
import msvcrt
import os
import sys
import time
from pathlib import Path


def _read_lock_owner(info_path):
    try:
        data = json.loads(info_path.read_text('utf8'))
        bits = []
        if data.get('pid'):
            bits.append(f"pid={data['pid']}")
        if data.get('cases'):
            cases = data['cases']
            total = data.get('totalCases') or len(cases)
            tail = f"+{total - len(cases)}" if total > len(cases) else ''
            bits.append('cases=' + ','.join(cases[:6]) + tail)
        if data.get('startedAt'):
            bits.append(f"started={data['startedAt'][:19]}")
        if data.get('outDir'):
            bits.append(f"dir={data['outDir']}")
        return ', '.join(bits)
    except (OSError, ValueError, TypeError):
        return ''


class Job:
    """Kill only assigned game processes when the last handle closes, even on runner crash."""
    def __init__(self, base, wait_seconds=0, metadata=None):
        base = Path(base)
        base.mkdir(parents=True, exist_ok=True)
        self.info_path = base / 'runner.lock.info'
        self.lock = (base / 'runner.lock').open('a+b')
        deadline = time.monotonic() + max(0.0, float(wait_seconds or 0))
        notified = False
        while True:
            try:
                msvcrt.locking(self.lock.fileno(), msvcrt.LK_NBLCK, 1)
                break
            except OSError:
                owner = _read_lock_owner(self.info_path)
                if time.monotonic() < deadline:
                    if not notified:
                        detail = f' ({owner})' if owner else ''
                        print(f'Waiting up to {int(wait_seconds)}s for active LiveTest lock{detail}...', file=sys.stderr, flush=True)
                        notified = True
                    time.sleep(1.0)
                    continue
                self.lock.close()
                suffix = f' [{owner}]' if owner else ''
                raise RuntimeError(f'Another LiveTest run owns the installation log{suffix}') from None
        info = dict(pid=os.getpid(), **(metadata or {}))
        try:
            self.info_path.write_text(json.dumps(info, ensure_ascii=False), 'utf8')
        except OSError:
            pass
        self.api = ct.WinDLL('kernel32', use_last_error=True)
        create = self.api.CreateJobObjectW
        create.restype = w.HANDLE
        self.handle = w.HANDLE(create(None, None))
        if not self.handle:
            self.close()
            raise ct.WinError(ct.get_last_error())
        # JOBOBJECT_EXTENDED_LIMIT_INFORMATION, BasicLimitInformation.LimitFlags at offset 16.
        limits = ct.create_string_buffer(144 if ct.sizeof(ct.c_void_p) == 8 else 112)
        ct.c_uint32.from_buffer(limits, 16).value = 0x2000
        if not self.api.SetInformationJobObject(self.handle, 9, limits, len(limits)):
            self.close()
            raise ct.WinError(ct.get_last_error())

    def set_metadata(self, **extra):
        try:
            cur = json.loads(self.info_path.read_text('utf8')) if self.info_path.is_file() else {}
            cur.update(extra)
            self.info_path.write_text(json.dumps(cur, ensure_ascii=False), 'utf8')
        except (OSError, ValueError):
            pass

    def own(self, child):
        if not self.api.AssignProcessToJobObject(self.handle, w.HANDLE(int(child._handle))):
            raise ct.WinError(ct.get_last_error())

    def close(self):
        if getattr(self, 'handle', None):
            self.api.CloseHandle(self.handle)
            self.handle = None
        try:
            self.info_path.unlink(missing_ok=True)
        except OSError:
            pass
        try:
            self.lock.close()
        except OSError:
            pass
