"""Windows-only single run lease and process ownership."""
import ctypes as ct
from ctypes import wintypes as w
import msvcrt
import os
from pathlib import Path


class Job:
    """Kill only assigned game processes when the last handle closes, even on runner crash."""
    def __init__(self, base):
        base.mkdir(parents=True,exist_ok=True)
        self.lock=(base/'runner.lock').open('a+b')
        try:
            msvcrt.locking(self.lock.fileno(),msvcrt.LK_NBLCK,1)
        except OSError:
            raise RuntimeError('Another LiveTest run owns the installation log') from None
        self.api=ct.WinDLL('kernel32',use_last_error=True)
        create=self.api.CreateJobObjectW
        create.restype=w.HANDLE
        self.handle=w.HANDLE(create(None,None))
        if not self.handle:
            raise ct.WinError(ct.get_last_error())
        # JOBOBJECT_EXTENDED_LIMIT_INFORMATION, BasicLimitInformation.LimitFlags at offset 16.
        limits=ct.create_string_buffer(144 if ct.sizeof(ct.c_void_p)==8 else 112)
        ct.c_uint32.from_buffer(limits,16).value=0x2000
        if not self.api.SetInformationJobObject(self.handle,9,limits,len(limits)):
            raise ct.WinError(ct.get_last_error())

    def own(self, child):
        if not self.api.AssignProcessToJobObject(self.handle,w.HANDLE(int(child._handle))):
            raise ct.WinError(ct.get_last_error())

    def close(self):
        self.api.CloseHandle(self.handle)
        self.lock.close()
