"""Synthetic workspaces only. No real archives, game binaries or in-place cleanup."""
import json
import os
import stat
import subprocess
import sys
import unittest
import uuid
import zipfile
from pathlib import Path
from unittest.mock import patch

import qa

LAB = None
DLL = qa.DATA + "/DealOrForce.dll"
CORE = {
    "Deal or Force.exe": b"dummy executable" * 500,
    "Deal or Force.pck": b"dummy pack" * 500,
    DLL: b"dummy assembly" * 500,
    qa.DATA + "/DealOrForce.deps.json": b"{}",
    qa.DATA + "/DealOrForce.runtimeconfig.json": b"{}",
}
KEEP = ["game/save.dofsave", "mods/user/source.cs", "proof/reference.csv", "secret.pfx",
        "build/last.zip", "game/tool.dll", qa.DATA + "/my.json", "logs/error.txt"]


def snapshot(directory):
    return {p: (p.stat().st_mtime_ns, p.read_bytes()) for p in directory.rglob("*") if p.is_file()}


class WorkspaceTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        if LAB is None:
            raise RuntimeError("Pass an absolute test parent")
        with qa.ExitStack() as stack:
            qa.pin(stack, qa.local(LAB))
            cls.batch = LAB / ("synthetic-" + uuid.uuid4().hex)
            cls.batch.mkdir()

    def setUp(self):
        self.folder = self.batch / uuid.uuid4().hex
        self.folder.mkdir()
        self.archive = self.folder / "synthetic.zip"
        with zipfile.ZipFile(self.archive, "x") as package:
            for name, data in CORE.items():
                package.writestr("Fake/" + name, data)
            for name in KEEP:
                package.writestr("Fake/" + name, b"protected placeholder")

    def make(self, mode="preview"):
        self.run = Path(qa.prepare(self.folder, self.archive, mode)["run"])
        self.base = self.run / mode
        self.dll = self.base / DLL
        self.token = qa.review(self.run, self.archive)["receipt"]
        return self.run

    def rejected(self, reason=""):
        with self.assertRaisesRegex((ValueError, OSError), reason):
            qa.review(self.run, self.archive, self.token)
        self.assertTrue((self.base / "Deal or Force.exe").is_file())

    def swap(self, path):
        target = path.with_name(path.name + ".old")
        for p in (path, target):
            self.assertTrue(p.resolve().is_relative_to(self.folder.resolve()))
        return path.rename(target)

    def test_preview_dry_run_and_cleanup(self):
        self.make()
        extra = self.base / qa.DATA / "new.dll"
        extra.write_bytes(b"unowned")
        before = snapshot(self.folder)
        report = qa.review(self.run, self.archive, details=True)
        self.assertEqual(before, snapshot(self.folder))
        self.assertEqual(set(report["allocation_by_file"]), CORE.keys())
        self.assertGreater(report["allocated_bytes"], 0)
        result = qa.review(self.run, self.archive, report["receipt"])
        self.assertEqual(result["status"], "applied")
        self.assertIn("free_after", result)
        self.assertEqual(snapshot(self.folder), {p: row for p, row in before.items()
                                                if p not in {self.base / rel for rel in CORE}})

    def test_runtime_and_independent_runs(self):
        first = self.make("r2r")
        self.assertEqual(set(snapshot(first)), {first / qa.MARKER,
                         *(first / "r2r" / n for n in CORE if n.startswith(qa.DATA))})
        other = self.make()
        preserved = snapshot(first)
        with self.assertRaisesRegex(ValueError, "receipt"):
            qa.review(first, self.archive, self.token)
        qa.review(other, self.archive, self.token)
        self.assertEqual(snapshot(first), preserved)
        self.assertEqual(qa.review(first, self.archive)["candidates"], 3)

    def test_length(self):
        self.make()
        self.dll.write_bytes(b"shorter")
        self.rejected("size changed")

    def test_same_size_edit(self):
        self.make()
        self.dll.write_bytes(b"!" * self.dll.stat().st_size)
        self.rejected("content differs")

    def test_identical_replacement(self):
        self.make()
        old = self.swap(self.dll)
        self.dll.write_bytes(old.read_bytes())
        self.rejected("replaced")

    def test_archive_missing_then_replaced(self):
        self.make()
        old = self.swap(self.archive)
        self.rejected()
        self.archive.write_bytes(old.read_bytes())
        self.rejected("ZIP changed")

    def test_modified_zip_in_place(self):
        self.make()
        with self.archive.open("ab") as out:
            out.write(b"modified")
        self.rejected("ZIP changed")

    def test_replaced_parent(self):
        self.make()
        old = self.swap(self.dll.parent)
        self.dll.parent.mkdir()
        for p in old.iterdir():
            self.assertTrue(p.resolve().is_relative_to(self.folder.resolve()))
            p.rename(self.dll.parent / p.name)
        self.rejected("replaced")

    def test_edited_marker(self):
        self.make()
        marker = self.run / qa.MARKER
        data = json.loads(marker.read_bytes())
        data["files"]["../unowned"] = data["files"].pop(DLL)
        marker.write_bytes(qa.encode(data))
        with self.assertRaisesRegex(ValueError, "manifest"):
            qa.review(self.run, self.archive)
        self.rejected("receipt")

    def test_hardlink(self):
        self.make()
        (self.folder / "other").hardlink_to(self.dll)
        self.rejected("hard link")

    def test_extra_ntfs_stream(self):
        self.make()
        Path(str(self.dll) + ":user_data").write_bytes(b"also protected")
        self.rejected("extra NTFS stream")

    def test_copied_marker_in_another_run(self):
        first = self.make()
        self.make()
        (self.run / qa.MARKER).write_bytes((first / qa.MARKER).read_bytes())
        self.rejected("root or marker")

    def test_directory_link(self):
        self.make()
        target = self.swap(self.dll.parent)
        try:
            self.dll.parent.symlink_to(target, target_is_directory=True)
        except OSError as error:
            if error.winerror == 1314:
                self.skipTest("Windows does not allow symlink creation")
            raise
        self.rejected("reparse")

    def test_other_process(self):
        self.make()
        script = "import sys; f=open(sys.argv[1],'rb');print('ready',flush=True);sys.stdin.read()"
        with subprocess.Popen([sys.executable, "-I", "-B", "-c", script, str(self.dll)],
                              stdout=subprocess.PIPE, stdin=subprocess.PIPE,
                              creationflags=subprocess.CREATE_NO_WINDOW) as other:
            try:
                self.assertEqual(other.stdout.readline().strip(), b"ready")
                self.rejected()
            finally:
                other.stdin.close()
        self.assertEqual(qa.review(self.run, self.archive)["candidates"], len(CORE))

    def test_unsafe_zip_names(self):
        for name in ("Fake/../escape", "Fake/C:/escape", "Fake/a:stream", "Fake/CON",
                     "/absolute", "Fake/Case.", "Fake/" + DLL.upper(), "Fake/dir\\..\\x"):
            with self.subTest(name=name), zipfile.ZipFile(self.archive, "r") as src:
                with zipfile.ZipFile(self.folder / ("fixture-" + uuid.uuid4().hex + ".zip"), "x") as bad:
                    for item in src.infolist():
                        bad.writestr(item.filename, b"fake")
                    bad.writestr(name, b"bad")
                    with self.assertRaises(ValueError):
                        qa.outputs(bad, "preview")

    def test_zip_symlink_and_failure_report(self):
        with zipfile.ZipFile(self.archive, "a") as package:
            info = zipfile.ZipInfo("Fake/symlink")
            info.external_attr = stat.S_IFLNK << 16
            package.writestr(info, b"target")
        with self.assertRaisesRegex(ValueError, "link or special"):
            qa.prepare(self.folder, self.archive, "preview")
        self.assertEqual(len(list(self.folder.glob("qa-*/failed-*.json"))), 1)
        self.assertFalse(list(self.folder.glob("qa-*/" + qa.MARKER)))

    def test_no_space(self):
        with patch.object(qa, "RESERVE", 10**20), self.assertRaisesRegex(ValueError, "space"):
            qa.prepare(self.folder, self.archive, "preview")
        self.assertEqual(len(list(self.folder.glob("qa-*/failed-*.json"))), 1)


if __name__ == "__main__":
    LAB = Path(sys.argv.pop(1)) if len(sys.argv) > 1 else None
    unittest.main(verbosity=2)
