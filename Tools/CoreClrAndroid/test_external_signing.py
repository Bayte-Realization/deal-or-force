"""Run with python -m unittest discover -s Tools/CoreClrAndroid. No SDK or key needed."""
import io
import os
from pathlib import Path
import shutil
import sys
import tempfile
import unittest
from unittest.mock import patch
from zipfile import ZipFile, ZIP_STORED, ZIP_DEFLATED

with patch.dict(os.environ, {"ANDROID_HOME": "."}):
    import build


def sdk_command(tool, *args):
    if tool == "zipalign.exe":
        shutil.copyfile(args[-2], args[-1])
    elif tool != "aapt2.exe":
        raise AssertionError(tool)
    return "test package"


class StorePackagingTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)
        self.enterContext(patch.object(build, "tool", side_effect=str))
        self.enterContext(patch.object(build, "run", side_effect=sdk_command))
        libraries = {"libcoreclr.so": b"core", "libmonosgen-2.0.so": b"shim"}
        self.pack = self.enterContext(patch.object(build, "coreclr_pack", return_value=(b"pack", libraries)))
        self.apk_sign = self.enterContext(patch.object(build, "sign_debug_apk"))
        self.aab_sign = self.enterContext(patch.object(build, "sign_bundle"))

    def fixture(self, suffix):
        path = self.root / ("source." + suffix)
        module = "assetPackInstallTime/" if suffix == "aab" else ""
        lib = ("base/" if suffix == "aab" else "") + build.LIB
        with ZipFile(path, "w") as archive:
            archive.writestr(lib + "libmonosgen-2.0.so", b"mono")
            archive.writestr(lib + "libmono-component-debugger.so", b"debugger")
            archive.writestr(lib + "libgodot_android.so", b"engine")
            archive.writestr("META-INF/OLD.RSA", b"test")
            archive.writestr("META-INF/terms.txt", b"regular")
            archive.writestr(module + build.PUBLISH + "Game.dll", b"assembly")
            archive.writestr("AndroidManifest.xml", build.OLD_PACKAGE.encode())
            archive.writestr("BundleConfig.pb", b"[pP][aA][cC][kK]")
        return path

    def export(self, src, dest, *options):
        args = ["build.py", str(src), str(dest), "--work", str(self.root), *options]
        with patch.object(sys, "argv", args), patch("sys.stderr", io.StringIO()):
            build.main()

    def verify_pack(self, dest, prefix, compression):
        self.apk_sign.assert_not_called()
        self.aab_sign.assert_not_called()
        self.assertEqual(self.pack.call_args.args[0], {"Game.dll": b"assembly"})
        with ZipFile(dest) as archive:
            self.assertNotIn("META-INF/OLD.RSA", archive.namelist())
            self.assertEqual(archive.read("META-INF/terms.txt"), b"regular")
            self.assertEqual(archive.getinfo(prefix + "assets/coreclr.pack").compress_type, ZIP_STORED)
            self.assertEqual(archive.getinfo(prefix + build.LIB + "libcoreclr.so").compress_type, compression)
            lib = prefix + build.LIB
            self.assertEqual(archive.namelist().count(lib + "libmonosgen-2.0.so"), 1)
            self.assertEqual(archive.read(lib + "libmonosgen-2.0.so"), b"shim")
            self.assertNotIn(lib + "libmono-component-debugger.so", archive.namelist())
            self.assertEqual(archive.read(lib + "libgodot_android.so"), b"engine")

    def test_external_apk(self):
        dst = self.root / "game-unsigned.apk"
        self.export(self.fixture("apk"), dst, "--package", "com.bayterealization.dofitchfull", "--external-signing")
        self.verify_pack(dst, "", ZIP_STORED)
        with ZipFile(dst) as apk:
            self.assertEqual(apk.read("AndroidManifest.xml"), b"com.bayterealization.dofitchfull")

    def test_external_bundle(self):
        dst = self.root / "game-unsigned.aab"
        self.export(self.fixture("aab"), dst, "--external-signing")
        self.verify_pack(dst, "base/", ZIP_DEFLATED)

    def test_standard_signers(self):
        self.export(self.fixture("apk"), self.root / "game.apk")
        self.apk_sign.assert_called_once()
        self.aab_sign.assert_not_called()
        self.export(self.fixture("aab"), self.root / "game.aab")
        self.aab_sign.assert_called_once()

    def test_external_output_must_be_new_and_explicit(self):
        src = self.fixture("apk")
        used = self.root / "keep-unsigned.apk"
        used.write_bytes(b"untouched")
        for path in (src, used, self.root / "game.apk", self.root / "game-unsigned.aab"):
            with self.assertRaises(SystemExit):
                self.export(src, path, "--external-signing")
        self.assertEqual(used.read_bytes(), b"untouched")
        self.pack.assert_not_called()
