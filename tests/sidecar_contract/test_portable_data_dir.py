"""Sidecars keep their files in the folder the app hands them (UCX_DATA_DIR).

A portable copy of the app keeps its data next to the app, so a sidecar that
fell back to %LOCALAPPDATA% would write into the user profile behind its back.
"""

from __future__ import annotations

import importlib.util
import os
import sys
import tempfile
import unittest
from pathlib import Path
from unittest import mock


ROOT = Path(__file__).resolve().parents[2]


def _load(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    assert spec and spec.loader
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


ucx_log = _load("ucx_log_portable", ROOT / "tools" / "_lib" / "ucx_log.py")
anime4k = _load("anime_upscale_portable", ROOT / "tools" / "anime-upscale" / "sidecar.py")
gainmap = _load("gainmap_portable", ROOT / "tools" / "gainmap" / "sidecar.py")
videotag = _load("videotag_portable", ROOT / "tools" / "videotag" / "sidecar.py")
face_enhance = _load("video_face_enhance_portable", ROOT / "tools" / "video-face-enhance" / "sidecar.py")


class PortableDataDirTests(unittest.TestCase):
    def setUp(self) -> None:
        self._temp = tempfile.TemporaryDirectory()
        self.addCleanup(self._temp.cleanup)
        base = Path(self._temp.name)
        self.data = base / "usb" / "UniversalConverterX" / "data"
        self.profile = base / "profile"
        cleared = {
            name: ""
            for name in ("UCX_ANIME4K_SHADERS", "UCX_GAINMAP_RUNTIME", "UCX_MODEL_DIR", "UCX_FACERESTORE_EXE")
        }
        env = mock.patch.dict(os.environ, {**cleared, "LOCALAPPDATA": str(self.profile)})
        env.start()
        self.addCleanup(env.stop)
        for name in cleared:
            os.environ.pop(name)

    def _portable(self):
        return mock.patch.dict(os.environ, {"UCX_DATA_DIR": str(self.data)})

    def test_every_data_path_follows_the_app_data_folder(self) -> None:
        with self._portable():
            paths = {
                "logs": ucx_log._log_dir(),
                "anime4k": anime4k._shader_dir(),
                "gainmap": gainmap._runtime_root(),
                "videotag": videotag.model_root(mock.Mock(model_dir=None)),
            }

        self.assertEqual(self.data / "logs", paths["logs"])
        self.assertEqual(self.data / "models" / "anime4k" / anime4k._ANIME4K_VERSION, paths["anime4k"])
        self.assertEqual(self.data / "tools" / "gainmap-runtime", paths["gainmap"])
        self.assertEqual((self.data / "models" / "videotag").resolve(), paths["videotag"])
        for name, path in paths.items():
            self.assertNotIn(str(self.profile), str(path), name)

    def test_without_the_app_folder_the_profile_folder_still_works(self) -> None:
        app = self.profile / "UniversalConverterX"

        self.assertEqual(app / "logs", ucx_log._log_dir())
        self.assertEqual(app / "models" / "anime4k" / anime4k._ANIME4K_VERSION, anime4k._shader_dir())
        self.assertEqual(app / "tools" / "gainmap-runtime", gainmap._runtime_root())
        self.assertEqual((app / "models" / "videotag").resolve(), videotag.model_root(mock.Mock(model_dir=None)))

    def test_face_enhance_finds_facerestore_installed_in_the_app_data_folder(self) -> None:
        exe = self.data / "tools" / "facerestore" / "facerestore.exe"
        exe.parent.mkdir(parents=True)
        exe.write_bytes(b"")
        elsewhere = Path(self._temp.name) / "runtime" / "video-face-enhance"
        elsewhere.mkdir(parents=True)

        with self._portable(), mock.patch.object(face_enhance, "runtime_dir", return_value=elsewhere):
            self.assertEqual([str(exe)], face_enhance.find_facerestore_command())


if __name__ == "__main__":
    unittest.main()
