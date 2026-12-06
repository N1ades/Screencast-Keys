import hashlib
import json
from pathlib import Path
import re
import subprocess
import sys
import tarfile
import tempfile
import unittest
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]


class ScreencastKeysReleaseTests(unittest.TestCase):
    def test_vpm_zip_and_unitypackage_build_and_verify(self):
        with tempfile.TemporaryDirectory() as tmp:
            out_dir = Path(tmp) / "dist"
            subprocess.run(
                [sys.executable, str(ROOT / "scripts" / "build_release.py"), "--version", "0.1.99", "--out", str(out_dir)],
                check=True,
                capture_output=True,
                text=True,
            )

            zip_path = out_dir / "dev.nyades.screencast-keys-0.1.99.zip"
            pkg_path = out_dir / "ScreencastKeys-v0.1.99.unitypackage"
            sums_path = out_dir / "SHA256SUMS.txt"

            self.assertTrue(zip_path.is_file())
            self.assertTrue(pkg_path.is_file())
            self.assertTrue(sums_path.is_file())

            with ZipFile(zip_path) as zf:
                names = set(zf.namelist())
                self.assertIn("package.json", names)
                self.assertIn("Editor/ScreencastKeys.cs", names)
                self.assertIn("Editor/Nyades.ScreencastKeys.Editor.asmdef", names)
                manifest = json.loads(zf.read("package.json"))
                self.assertEqual(manifest["name"], "dev.nyades.screencast-keys")
                self.assertEqual(manifest["version"], "0.1.99")
                self.assertEqual(
                    manifest["legacyFolders"]["Assets/Nyades/Screencast Keys"],
                    "2af5c126ac2dcd943bcd1b936a717445",
                )
                asmdef = json.loads(zf.read("Editor/Nyades.ScreencastKeys.Editor.asmdef"))
                self.assertEqual(asmdef["includePlatforms"], ["Editor"])

                # Verify all 4 icon GUIDs referenced in ScreencastKeys.cs exist in packaged .meta files
                cs_text = zf.read("Editor/ScreencastKeys.cs").decode("utf-8")
                expected_guids = set(re.findall(r'Load\("([0-9a-f]{32})"\)', cs_text))
                self.assertEqual(len(expected_guids), 4)
                meta_guids = set()
                for name in names:
                    if name.endswith(".meta"):
                        m = re.search(rb"^guid:\s*([0-9a-f]{32})\s*$", zf.read(name), re.M)
                        self.assertIsNotNone(m, f"Missing GUID in {name}")
                        meta_guids.add(m.group(1).decode("ascii"))
                self.assertTrue(expected_guids.issubset(meta_guids))

            with tarfile.open(pkg_path, "r:gz") as tf:
                members = {m.name: tf.extractfile(m).read() for m in tf.getmembers() if m.isfile()}
                pathnames = {v.decode("utf-8") for k, v in members.items() if k.endswith("/pathname")}
                self.assertIn("Assets/Nyades/Screencast Keys/Editor/ScreencastKeys.cs", pathnames)
                self.assertIn("Assets/Nyades/Screencast Keys/Editor/Nyades.ScreencastKeys.Editor.asmdef", pathnames)

            for line in sums_path.read_text(encoding="utf-8").splitlines():
                digest, fname = line.split("  ", 1)
                self.assertEqual(digest, hashlib.sha256((out_dir / fname).read_bytes()).hexdigest())

    def test_reproducible_output(self):
        with tempfile.TemporaryDirectory() as tmp:
            d1 = Path(tmp) / "d1"
            d2 = Path(tmp) / "d2"
            subprocess.run([sys.executable, str(ROOT / "scripts" / "build_release.py"), "--version", "0.1.99", "--out", str(d1)], check=True, capture_output=True)
            subprocess.run([sys.executable, str(ROOT / "scripts" / "build_release.py"), "--version", "0.1.99", "--out", str(d2)], check=True, capture_output=True)
            for fname in ("dev.nyades.screencast-keys-0.1.99.zip", "ScreencastKeys-v0.1.99.unitypackage", "SHA256SUMS.txt"):
                self.assertEqual((d1 / fname).read_bytes(), (d2 / fname).read_bytes())


if __name__ == "__main__":
    unittest.main()
