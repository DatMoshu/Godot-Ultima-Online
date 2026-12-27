"""Run a command on a Windows desktop of its own: real GPU, real frames, nothing on anybody's screen.

    python -I tools/guo/desktop.py -- <command> [args...]

Windows gives each desktop its own windows, keyboard focus and input. A window
opened on a new desktop is never shown, never in the taskbar and cannot take
focus, yet it renders on the real graphics card. The command and every process
it starts live there; this wrapper waits for it and returns its exit code.
Killing the wrapper kills them all (a job object). Standard output and error
are the wrapper's own, so callers redirect them as usual.

On Linux and macOS there is nothing to do here: the command is just run.
"""

from __future__ import annotations

import os
import subprocess
import sys

GENERIC_ALL = 0x10000000
CREATE_SUSPENDED = 0x00000004
CREATE_UNICODE_ENVIRONMENT = 0x00000400
STARTF_USESTDHANDLES = 0x00000100
HANDLE_FLAG_INHERIT = 0x00000001
JOB_OBJECT_EXTENDED_LIMIT_INFORMATION = 9
JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000
INFINITE = 0xFFFFFFFF


def run(command: list[str]) -> int:
    if sys.platform != "win32":
        return subprocess.call(command)

    import ctypes
    from ctypes import wintypes as w

    user32 = ctypes.WinDLL("user32", use_last_error=True)
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

    class STARTUPINFOW(ctypes.Structure):
        _fields_ = [("cb", w.DWORD), ("lpReserved", w.LPWSTR), ("lpDesktop", w.LPWSTR), ("lpTitle", w.LPWSTR),
                    ("dwX", w.DWORD), ("dwY", w.DWORD), ("dwXSize", w.DWORD), ("dwYSize", w.DWORD),
                    ("dwXCountChars", w.DWORD), ("dwYCountChars", w.DWORD), ("dwFillAttribute", w.DWORD),
                    ("dwFlags", w.DWORD), ("wShowWindow", w.WORD), ("cbReserved2", w.WORD),
                    ("lpReserved2", ctypes.c_void_p), ("hStdInput", w.HANDLE), ("hStdOutput", w.HANDLE),
                    ("hStdError", w.HANDLE)]

    class PROCESS_INFORMATION(ctypes.Structure):
        _fields_ = [("hProcess", w.HANDLE), ("hThread", w.HANDLE), ("dwProcessId", w.DWORD), ("dwThreadId", w.DWORD)]

    class BASIC_LIMITS(ctypes.Structure):
        _fields_ = [("PerProcessUserTimeLimit", ctypes.c_int64), ("PerJobUserTimeLimit", ctypes.c_int64),
                    ("LimitFlags", w.DWORD), ("MinimumWorkingSetSize", ctypes.c_size_t),
                    ("MaximumWorkingSetSize", ctypes.c_size_t), ("ActiveProcessLimit", w.DWORD),
                    ("Affinity", ctypes.c_size_t), ("PriorityClass", w.DWORD), ("SchedulingClass", w.DWORD)]

    class EXTENDED_LIMITS(ctypes.Structure):
        _fields_ = [("BasicLimitInformation", BASIC_LIMITS), ("IoInfo", ctypes.c_uint64 * 6),
                    ("ProcessMemoryLimit", ctypes.c_size_t), ("JobMemoryLimit", ctypes.c_size_t),
                    ("PeakProcessMemoryUsed", ctypes.c_size_t), ("PeakJobMemoryUsed", ctypes.c_size_t)]

    user32.CreateDesktopW.restype = w.HANDLE
    user32.CreateDesktopW.argtypes = [w.LPCWSTR, w.LPCWSTR, ctypes.c_void_p, w.DWORD, w.DWORD, ctypes.c_void_p]
    user32.CloseDesktop.argtypes = [w.HANDLE]
    kernel32.GetStdHandle.restype = w.HANDLE
    kernel32.SetHandleInformation.argtypes = [w.HANDLE, w.DWORD, w.DWORD]
    kernel32.CreateJobObjectW.restype = w.HANDLE
    kernel32.CreateJobObjectW.argtypes = [ctypes.c_void_p, w.LPCWSTR]
    kernel32.SetInformationJobObject.argtypes = [w.HANDLE, ctypes.c_int, ctypes.c_void_p, w.DWORD]
    kernel32.AssignProcessToJobObject.argtypes = [w.HANDLE, w.HANDLE]
    kernel32.CreateProcessW.argtypes = [w.LPCWSTR, w.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, w.BOOL, w.DWORD,
                                        ctypes.c_void_p, w.LPCWSTR, ctypes.c_void_p, ctypes.c_void_p]
    kernel32.ResumeThread.argtypes = [w.HANDLE]
    kernel32.WaitForSingleObject.argtypes = [w.HANDLE, w.DWORD]
    kernel32.GetExitCodeProcess.argtypes = [w.HANDLE, ctypes.POINTER(w.DWORD)]
    kernel32.TerminateProcess.argtypes = [w.HANDLE, w.UINT]
    kernel32.CloseHandle.argtypes = [w.HANDLE]

    def fail(what: str) -> OSError:
        return ctypes.WinError(ctypes.get_last_error(), what)

    name = f"guo-agent-{os.getpid()}"
    desktop = user32.CreateDesktopW(name, None, None, 0, GENERIC_ALL, None)
    if not desktop:
        raise fail("CreateDesktop")

    job = kernel32.CreateJobObjectW(None, None)
    limits = EXTENDED_LIMITS()
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
    if not job or not kernel32.SetInformationJobObject(job, JOB_OBJECT_EXTENDED_LIMIT_INFORMATION,
                                                       ctypes.byref(limits), ctypes.sizeof(limits)):
        raise fail("job object")

    startup = STARTUPINFOW()
    startup.cb = ctypes.sizeof(startup)
    startup.lpDesktop = name
    startup.dwFlags = STARTF_USESTDHANDLES
    for field, which in (("hStdInput", -10), ("hStdOutput", -11), ("hStdError", -12)):
        handle = kernel32.GetStdHandle(which)
        if handle and handle != w.HANDLE(-1).value:
            kernel32.SetHandleInformation(handle, HANDLE_FLAG_INHERIT, HANDLE_FLAG_INHERIT)
            setattr(startup, field, handle)

    process = PROCESS_INFORMATION()
    line = ctypes.create_unicode_buffer(subprocess.list2cmdline(command))
    if not kernel32.CreateProcessW(None, line, None, None, True, CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT,
                                   None, None, ctypes.byref(startup), ctypes.byref(process)):
        raise fail(f"CreateProcess {command[0]}")

    # Into the job while still suspended, so nothing it starts can slip out of it.
    if not kernel32.AssignProcessToJobObject(job, process.hProcess):
        kernel32.TerminateProcess(process.hProcess, 1)
        raise fail("AssignProcessToJobObject")
    kernel32.ResumeThread(process.hThread)
    kernel32.CloseHandle(process.hThread)

    kernel32.WaitForSingleObject(process.hProcess, INFINITE)
    code = w.DWORD(1)
    kernel32.GetExitCodeProcess(process.hProcess, ctypes.byref(code))
    kernel32.CloseHandle(process.hProcess)
    kernel32.CloseHandle(job)
    user32.CloseDesktop(desktop)
    return code.value


def main(argv: list[str]) -> int:
    if argv[:1] == ["--"]:
        argv = argv[1:]
    if not argv:
        print("usage: desktop.py -- <command> [args...]", file=sys.stderr)
        return 2
    return run(argv)


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
