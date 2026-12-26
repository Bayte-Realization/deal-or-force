"""Exercise the Android library packaging contract without a phone, SDK or signing key."""
import io
import os
from pathlib import Path
import struct
import tempfile
import unittest
import warnings
import zipfile

os.environ.setdefault("LOCALAPPDATA", tempfile.gettempdir())
if __package__:
    from . import build
else:
    import build


def image(machine=183, alignment=16384):
    data = bytearray(120)
    data[:7] = b"\x7fELF\x02\x01\x01"
    struct.pack_into("<HH", data, 16, 3, machine)
    struct.pack_into("<Q", data, 32, 64)
    struct.pack_into("<HH", data, 54, 56, 1)
    struct.pack_into("<IIQQQQQQ", data, 64, 1, 5, 0, 0, 0, 120, 120, alignment)
    return bytes(data)


class KernelPackagingTests(unittest.TestCase):
    def test_only_arm64_loadable_images(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "libdof_kernels.so"
            path.write_bytes(image())
            self.assertEqual(image(), build.arm64_kernels(path))
            for bad in (b"MZ", image(62), image(alignment=4096), image()[:-1],
                        image()[:64] + bytes(56), image(alignment=24576)):
                with self.subTest(header=bad[:20]), self.assertRaises(ValueError):
                    path.write_bytes(bad)
                    build.arm64_kernels(path)

    def test_inserts_or_verifies_one_copy(self):
        for bundle in (True, False):
            name = ("base/" if bundle else "") + build.KERNEL
            for present in (False, True):
                with zipfile.ZipFile(io.BytesIO(), "w") as src, zipfile.ZipFile(io.BytesIO(), "w") as out:
                    if present:
                        src.writestr(name, image())
                    build.include_kernels(src, out, image(), bundle)
                    self.assertEqual(out.namelist(), [name])
                    self.assertEqual(out.read(name), image())
                    self.assertEqual(out.getinfo(name).compress_type,
                                     zipfile.ZIP_DEFLATED if bundle else zipfile.ZIP_STORED)

    def test_absence_preserves_fallback(self):
        with zipfile.ZipFile(io.BytesIO(), "w") as z:
            build.include_kernels(z, z, None)
            self.assertEqual(z.namelist(), [])

    def test_conflicts_never_silently_replace_a_library(self):
        for old in ([b"obsolete"], [image(), image()]):
            with zipfile.ZipFile(io.BytesIO(), "w") as src, zipfile.ZipFile(io.BytesIO(), "w") as out:
                with warnings.catch_warnings():
                    warnings.simplefilter("ignore", UserWarning)
                    for data in old:
                        src.writestr(build.KERNEL, data)
                with self.assertRaises(ValueError):
                    build.include_kernels(src, out, image())
                self.assertEqual(out.namelist(), [])


if __name__ == "__main__":
    unittest.main()
