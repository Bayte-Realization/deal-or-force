"""Protect an optional local text snapshot with Windows DPAPI for the current user."""
import ctypes as ct
from functools import lru_cache
import os
import zlib


class Blob(ct.Structure):
    _fields_ = [("size", ct.c_uint32), ("data", ct.c_void_p)]


@lru_cache(maxsize=2)
def functions(decrypt):
    if os.name != "nt":
        raise OSError("The local snapshot needs Windows DPAPI")
    crypt = ct.WinDLL("crypt32.dll", use_last_error=True)
    api = crypt.CryptUnprotectData if decrypt else crypt.CryptProtectData
    api.argtypes = [ct.POINTER(Blob), ct.c_void_p, ct.c_void_p, ct.c_void_p,
                    ct.c_void_p, ct.c_uint32, ct.POINTER(Blob)]
    api.restype = ct.c_int
    free = ct.WinDLL("kernel32.dll").LocalFree
    free.argtypes = [ct.c_void_p]
    free.restype = ct.c_void_p
    return api, free


def transform(data, decrypt):
    api, free = functions(decrypt)
    buf = ct.create_string_buffer(data)
    src = Blob(len(data), ct.cast(buf, ct.c_void_p))
    out = Blob()
    # CRYPTPROTECT_UI_FORBIDDEN. Do not set CRYPTPROTECT_LOCAL_MACHINE.
    if not api(ct.byref(src), None, None, None, None, 1, ct.byref(out)):
        raise ct.WinError(ct.get_last_error())
    try:
        return ct.string_at(out.data, out.size)
    finally:
        free(out.data)


def protect(text):
    return transform(zlib.compress(text.encode("utf-8")), False)


def restore(blob):
    return zlib.decompress(transform(blob, True)).decode("utf-8")
