"""Windows handles for one local QA export. No fallback to deleting by name."""

import ctypes as c
import msvcrt
import os
from contextlib import contextmanager
from ctypes import wintypes as w
from typing import NamedTuple


class _Info(c.Structure):
    _fields_ = [
        ("attrs", w.DWORD), ("created", w.FILETIME), ("accessed", w.FILETIME),
        ("written", w.FILETIME), ("volume", w.DWORD), ("high", w.DWORD),
        ("low", w.DWORD), ("links", w.DWORD), ("index_hi", w.DWORD), ("index_lo", w.DWORD),
    ]


class _Standard(c.Structure):
    _fields_ = [("allocation", c.c_longlong), ("size", c.c_longlong),
                ("links", w.DWORD), ("pending", c.c_ubyte), ("directory", c.c_ubyte)]


def _kernel(name, result, *args):
    function = getattr(c.WinDLL("kernel32", use_last_error=True), name)
    function.argtypes = args
    function.restype = result
    return function


_open = _kernel("CreateFileW", w.HANDLE, w.LPCWSTR, w.DWORD, w.DWORD,
                w.LPVOID, w.DWORD, w.DWORD, w.HANDLE)
_info = _kernel("GetFileInformationByHandle", w.BOOL, w.HANDLE, c.POINTER(_Info))
_standard = _kernel("GetFileInformationByHandleEx", w.BOOL, w.HANDLE, c.c_int, w.LPVOID, w.DWORD)
_dispose = _kernel("SetFileInformationByHandle", w.BOOL, w.HANDLE, c.c_int, w.LPVOID, w.DWORD)
_close = _kernel("CloseHandle", w.BOOL, w.HANDLE)
_READ, _WRITE, _DELETE = 0x80000000, 0x40000000, 0x10000


def _check(ok):
    if not ok:
        raise c.WinError(c.get_last_error())


def _identity(handle, directory, candidate=False):
    info, std = _Info(), _Standard()
    _check(_info(handle, c.byref(info)))
    _check(_standard(handle, 1, c.byref(std), c.sizeof(std)))  # FileStandardInfo
    if std.pending or bool(std.directory) != directory or info.attrs & 0x400:
        raise ValueError("unexpected type, reparse point or pending deletion")
    if not directory and std.links != 1:
        raise ValueError("hard link")
    if candidate:
        # A hash of the unnamed data stream cannot vouch for notes or keys in
        # additional NTFS streams. Fail closed even if the stream list is too large.
        data = c.create_string_buffer(4096)
        _check(_standard(handle, 7, data, len(data)))  # FileStreamInfo
        if int.from_bytes(data.raw[:4], "little"):
            raise ValueError("extra NTFS stream")
    key = (info.volume, info.index_hi, info.index_lo, info.created.dwHighDateTime,
           info.created.dwLowDateTime)
    return "-".join(map(str, key)), std.allocation


class Locked(NamedTuple):
    identity: str
    allocated: int
    stream: object

    def discard(self):
        handle = msvcrt.get_osfhandle(self.stream.fileno())
        if _identity(handle, False, True)[0] != self.identity:
            raise ValueError("replaced during inspection")
        delete = c.c_ubyte(1)
        _check(_dispose(handle, 4, c.byref(delete), c.sizeof(delete)))  # FileDispositionInfo


@contextmanager
def locked(path, action):
    """Pin directories against rename and hold the exact verified file until disposition."""
    access, share, creation = {
        "directory": (0x80, 3, 3),   # READ_ATTRIBUTES, share read/write, OPEN_EXISTING
        "proof": (_READ, 1, 3),
        "create": (_WRITE, 0, 1),    # CREATE_NEW, never truncate an existing path
        "candidate": (_READ | _DELETE, 0, 3),
    }[action]
    # OPEN_REPARSE_POINT and BACKUP_SEMANTICS also cover directory junctions.
    handle = _open("\\\\?\\" + str(path), access, share, None, creation, 0x02200000, None)
    if handle == c.c_void_p(-1).value:
        raise c.WinError(c.get_last_error())
    try:
        identity, allocated = _identity(handle, action == "directory", action == "candidate")
        if action == "directory":
            yield Locked(identity, allocated, None)
        else:
            write = action == "create"
            flags = os.O_BINARY | (os.O_WRONLY if write else os.O_RDONLY)
            fd = msvcrt.open_osfhandle(handle, flags)
            handle = None  # the descriptor now owns it
            with os.fdopen(fd, "wb" if write else "rb") as stream:
                yield Locked(identity, allocated, stream)
    finally:
        if handle is not None:
            _close(handle)
