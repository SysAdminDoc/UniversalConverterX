"""Offline import and download-link contracts for every downloadable model pack.

Each case swaps a sidecar's pinned assets for a few small fake files, then runs
the real op entry points with every network call replaced by a recorder.
"""

from __future__ import annotations

import contextlib
import hashlib
import importlib.util
import io
import json
import os
import socket
import subprocess
import sys
import tempfile
import types
import unittest
import urllib.request
import zipfile
from pathlib import Path, PurePosixPath
from unittest import mock


ROOT = Path(__file__).resolve().parents[2]
TOOLS = ROOT / "tools"
sys.path.insert(0, str(TOOLS / "_lib"))
sys.path.insert(0, str(TOOLS / "whisper-stt"))

import ucx_assets  # noqa: E402
import diarization_pack  # noqa: E402


def _load(name: str, relative: str):
    spec = importlib.util.spec_from_file_location(name, TOOLS / relative)
    assert spec and spec.loader
    module = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = module
    spec.loader.exec_module(module)
    return module


alphacut = _load("ucx_import_alphacut", "alphacut/sidecar.py")
anime = _load("ucx_import_anime_upscale", "anime-upscale/sidecar.py")
bgremove = _load("ucx_import_bgremove", "bgremove/sidecar.py")
chatterbox = _load("ucx_import_chatterboxtts", "chatterboxtts/sidecar.py")
colorize = _load("ucx_import_colorize", "colorize/sidecar.py")
dia2 = _load("ucx_import_dia2tts", "dia2tts/sidecar.py")
facerestore = _load("ucx_import_facerestore", "facerestore/sidecar.py")
gainmap = _load("ucx_import_gainmap", "gainmap/sidecar.py")
parakeet = _load("ucx_import_parakeet_stt", "parakeet-stt/sidecar.py")
seedvr2 = _load("ucx_import_seedvr2", "seedvr2/sidecar.py")
superres = _load("ucx_import_superres", "superres/sidecar.py")
videotag = _load("ucx_import_videotag", "videotag/sidecar.py")
whisper = _load("ucx_import_whisper_stt", "whisper-stt/sidecar.py")


def _sha(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _content(label: str, index: int) -> bytes:
    # Distinct sizes inside one pack keep the files apart by size alone.
    return (hashlib.sha256(label.encode("utf-8")).digest() * 8)[: 64 + 5 * index]


def _fake(asset_id: str, filename: str, content: bytes, url: str | None = None,
          license_name: str = "MIT") -> ucx_assets.VerifiedAsset:
    return ucx_assets.VerifiedAsset(
        asset_id, filename, url or f"https://example.invalid/{filename}",
        len(content), _sha(content), license_name)


def _zip(members: dict[str, bytes]) -> bytes:
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w") as bundle:
        for name, data in members.items():
            bundle.writestr(zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0)), data)
    return buffer.getvalue()


def _events(text: str) -> list[dict]:
    return [json.loads(line) for line in text.splitlines() if line.strip()]


class _NetworkRecorder:
    def __init__(self) -> None:
        self.attempts: list[str] = []

    def __call__(self, *args, **kwargs):
        self.attempts.append(repr(args[:2]))
        raise OSError("network access is not allowed during an offline import")


@contextlib.contextmanager
def _no_network(test: unittest.TestCase):
    recorder = _NetworkRecorder()
    with mock.patch.object(socket, "create_connection", recorder), \
            mock.patch.object(socket.socket, "connect", recorder), \
            mock.patch.object(urllib.request, "urlopen", recorder):
        yield
    test.assertEqual([], recorder.attempts, "an offline op tried to reach the network")


def _run(test: unittest.TestCase, main, argv: list[str]) -> tuple[int, list[dict]]:
    output = io.StringIO()
    with _no_network(test), contextlib.redirect_stdout(output):
        code = main(argv)
    return int(code), _events(output.getvalue())


def _first(events: list[dict], name: str) -> dict:
    return next(event for event in events if event["event"] == name)


class _PackContract:
    """Import rules every pack shares. Cases swap in fakes and name their ops."""

    license_code = ""

    def setUp(self) -> None:
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.temp = Path(temp.name)
        self.install = self.temp / "install"
        self.models = self.install / "models"
        self.models.mkdir(parents=True)
        self.downloads = self.temp / "downloads"
        self.downloads.mkdir()
        self.stack = contextlib.ExitStack()
        self.addCleanup(self.stack.close)
        self.stack.enter_context(mock.patch.dict(os.environ, {"UCX_MODEL_DIR": str(self.models)}))

    # Hooks -----------------------------------------------------------------

    def fakes(self):
        """Context manager that pins fake assets; yields [(name, bytes)] in pack order."""
        raise NotImplementedError

    def run_op(self, op: str, source: Path | None = None, accept: bool = True):
        raise NotImplementedError

    def check_ready(self) -> bool:
        raise NotImplementedError

    def expected_files(self) -> list[dict]:
        raise NotImplementedError

    def expected_path(self) -> Path:
        raise NotImplementedError

    def download_name(self, name: str) -> str:
        return PurePosixPath(name).name

    # Helpers ---------------------------------------------------------------

    def write_downloads(self, files, folder: Path | None = None, skip=(), corrupt=()) -> Path:
        """Save files the way a phone browser does, renaming duplicates."""
        folder = folder or self.downloads
        folder.mkdir(parents=True, exist_ok=True)
        for name, content in files:
            if name in skip:
                continue
            if name in corrupt:
                content = bytes([content[0] ^ 0xFF]) + content[1:]
            base = Path(self.download_name(name))
            path = folder / base.name
            counter = 1
            while path.exists():
                path = folder / f"{base.stem} ({counter}){base.suffix}"
                counter += 1
            path.write_bytes(content)
        return folder

    def snapshot(self) -> dict[str, bytes]:
        return {
            path.relative_to(self.install).as_posix(): path.read_bytes()
            for path in sorted(self.install.rglob("*")) if path.is_file()
        }

    def leftovers(self) -> list[str]:
        markers = (".part", ".previous", ".staging", ".backup")
        return [
            path.relative_to(self.install).as_posix()
            for path in self.install.rglob("*")
            if any(marker in path.name for marker in markers)
        ]

    # Shared tests ----------------------------------------------------------

    def test_import_from_folder_then_check_reports_ready(self) -> None:
        with self.fakes() as files:
            self.write_downloads(files)
            code, events = self.run_op("import", self.downloads)

            self.assertEqual(0, code, events)
            self.assertEqual("complete", events[-1]["event"])
            self.assertTrue(any(event["event"] == "progress" for event in events))
            self.assertTrue(self.check_ready())
            _code, events = self.run_op("source")
            self.assertTrue(_first(events, "model_source")["installed"])
            self.assertEqual([], self.leftovers())

    def test_wrong_content_is_refused_and_installed_pack_is_untouched(self) -> None:
        with self.fakes() as files:
            self.write_downloads(files)
            self.assertEqual(0, self.run_op("import", self.downloads)[0])
            before = self.snapshot()
            target = files[0][0]
            bad = self.write_downloads(files, self.temp / "bad", corrupt={target})

            code, events = self.run_op("import", bad)

            self.assertNotEqual(0, code)
            self.assertEqual("model_import_mismatch", events[-1]["code"])
            self.assertIn(PurePosixPath(target).name, events[-1]["message"])
            self.assertIn("SHA-256", events[-1]["message"])
            self.assertEqual(before, self.snapshot())
            self.assertEqual([], self.leftovers())
            self.assertTrue(self.check_ready())

    def test_missing_file_is_named(self) -> None:
        with self.fakes() as files:
            missing = files[-1][0]
            self.write_downloads(files, skip={missing})

            code, events = self.run_op("import", self.downloads)

            self.assertNotEqual(0, code)
            self.assertEqual("model_import_missing", events[-1]["code"])
            self.assertIn(PurePosixPath(missing).name, events[-1]["message"])
            self.assertFalse(self.check_ready())
            self.assertEqual([], self.leftovers())

    def test_import_requires_the_download_license_flag(self) -> None:
        with self.fakes() as files:
            self.write_downloads(files)

            code, events = self.run_op("import", self.downloads, accept=False)

            self.assertNotEqual(0, code)
            self.assertEqual(self.license_code, events[-1]["code"])
            self.assertFalse(self.check_ready())

    def test_model_source_matches_pinned_constants(self) -> None:
        code, events = self.run_op("source")

        self.assertEqual(0, code, events)
        event = _first(events, "model_source")
        self.assertEqual(self.expected_files(), event["files"])
        self.assertFalse(event["installed"])
        self.assertEqual(str(self.expected_path()), event["path"])
        self.assertTrue(event["model"])
        self.assertTrue(event["license"])
        self.assertEqual("complete", events[-1]["event"])


class _SingleFileContract:
    def test_one_file_pack_imports_from_a_renamed_file(self) -> None:
        with self.fakes() as files:
            ((_name, content),) = files
            renamed = self.downloads / "download (2).bin"
            renamed.write_bytes(content)

            code, events = self.run_op("import", renamed)

            self.assertEqual(0, code, events)
            self.assertTrue(self.check_ready())

    def test_one_file_pack_imports_from_a_renamed_file_in_a_folder(self) -> None:
        with self.fakes() as files:
            ((_name, content),) = files
            (self.downloads / "unrelated.txt").write_bytes(b"x" * 7)
            (self.downloads / "download.bin").write_bytes(content)

            code, events = self.run_op("import", self.downloads)

            self.assertEqual(0, code, events)
            self.assertTrue(self.check_ready())


def _accept(accept: bool, flag: str = "--accept-license") -> list[str]:
    return [flag] if accept else []


# ── Single-file VerifiedAsset packs ──────────────────────────────────────────


class AlphaCutImportTests(_SingleFileContract, _PackContract, unittest.TestCase):
    license_code = "license_not_accepted"

    @contextlib.contextmanager
    def fakes(self):
        content = _content("alphacut", 0)
        real = alphacut.DEFAULT_MODEL
        asset = _fake(real.asset_id, real.filename, content, real.url, real.license)
        with mock.patch.object(alphacut, "DEFAULT_MODEL", asset):
            yield [(asset.filename, content)]

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["--model-source"],
            "import": ["--import-model", str(source), *_accept(accept)],
            "check": ["--check-model"],
        }[op]
        return _run(self, alphacut.main, [*argv, "--model-dir", str(self.models)])

    def check_ready(self):
        return _first(self.run_op("check")[1], "model_status")["ready"]

    def expected_files(self):
        model = alphacut.DEFAULT_MODEL
        return [{"name": model.filename, "url": model.url,
                 "size_bytes": model.size_bytes, "sha256": model.sha256}]

    def expected_path(self):
        return self.models

    def test_import_writes_the_download_ready_marker(self) -> None:
        with self.fakes() as files:
            self.write_downloads(files)
            self.assertEqual(0, self.run_op("import", self.downloads)[0])
            marker = self.models / f"{alphacut.DEFAULT_MODEL.filename}.sha256"
            self.assertEqual(alphacut.DEFAULT_MODEL.sha256, marker.read_text(encoding="ascii"))


class FaceRestoreImportTests(_SingleFileContract, _PackContract, unittest.TestCase):
    license_code = "license_not_accepted"

    @contextlib.contextmanager
    def fakes(self):
        content = _content("facerestore", 0)
        real = facerestore.GFPGAN_V14
        asset = _fake(real.asset_id, real.filename, content, real.url, real.license)
        with mock.patch.object(facerestore, "GFPGAN_V14", asset):
            yield [(asset.filename, content)]

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source"],
            "import": ["import-model", "--from", str(source), *_accept(accept)],
            "check": ["model-source"],
        }[op]
        return _run(self, facerestore.main, argv)

    def check_ready(self):
        # facerestore has no check op; model-source reports the verified state.
        return _first(self.run_op("check")[1], "model_source")["installed"]

    def expected_files(self):
        model = facerestore.GFPGAN_V14
        return [{"name": model.filename, "url": model.url,
                 "size_bytes": model.size_bytes, "sha256": model.sha256}]

    def expected_path(self):
        return self.models / "facerestore"


class SuperResImportTests(_SingleFileContract, _PackContract, unittest.TestCase):
    license_code = "license_not_accepted"
    model = "real-esrgan-x4plus"

    @contextlib.contextmanager
    def fakes(self):
        content = _content("superres", 0)
        real = superres.DOWNLOADS[self.model]
        asset = _fake(real.asset_id, real.filename, content, real.url, real.license)
        with mock.patch.dict(superres.DOWNLOADS, {self.model: asset}):
            yield [(asset.filename, content)]

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source", "--model", self.model],
            "import": ["import-model", "--model", self.model, "--from", str(source),
                       *_accept(accept)],
            "check": ["models"],
        }[op]
        return _run(self, superres.main, argv)

    def check_ready(self):
        events = self.run_op("check")[1]
        return next(event for event in events
                    if event["event"] == "upscale_model" and event["name"] == self.model)["ready"]

    def expected_files(self):
        model = superres.DOWNLOADS[self.model]
        return [{"name": model.filename, "url": model.url,
                 "size_bytes": model.size_bytes, "sha256": model.sha256}]

    def expected_path(self):
        return self.models / "superres"

    def test_every_model_source_matches_its_constant(self) -> None:
        for name, model in superres.DOWNLOADS.items():
            with self.subTest(model=name):
                _code, events = _run(self, superres.main, ["model-source", "--model", name])
                self.assertEqual(
                    [{"name": model.filename, "url": model.url,
                      "size_bytes": model.size_bytes, "sha256": model.sha256}],
                    _first(events, "model_source")["files"])

    def test_equal_size_model_under_the_exact_name_is_skipped(self) -> None:
        wanted = _content("superres-wanted", 3)
        other = bytes(reversed(wanted))
        real = superres.DOWNLOADS[self.model]
        asset = _fake(real.asset_id, real.filename, wanted, real.url, real.license)
        with mock.patch.dict(superres.DOWNLOADS, {self.model: asset}):
            (self.downloads / real.filename).write_bytes(other)
            (self.downloads / "RealESRGAN_x4plus (1).pth").write_bytes(wanted)

            code, events = self.run_op("import", self.downloads)

            self.assertEqual(0, code, events)
            self.assertEqual(wanted, (self.models / "superres" / real.filename).read_bytes())


class VideoTagImportTests(_SingleFileContract, _PackContract, unittest.TestCase):
    license_code = "license_not_accepted"

    @contextlib.contextmanager
    def fakes(self):
        content = _content("videotag", 0)
        with mock.patch.object(videotag, "MODEL_SIZE", len(content)), \
                mock.patch.object(videotag, "MODEL_SHA256", _sha(content)):
            yield [(videotag.MODEL_FILE, content)]

    def download_name(self, name):
        # A browser saves the file under the URL's own name.
        return PurePosixPath(videotag.MODEL_URL).name

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source"],
            "import": ["import-model", "--from", str(source), *_accept(accept)],
            "check": ["probe"],
        }[op]
        return _run(self, videotag.main, [*argv, "--model-dir", str(self.models)])

    def check_ready(self):
        return _first(self.run_op("check")[1], "backend")["model_ready"]

    def expected_files(self):
        return [{"name": videotag.MODEL_FILE, "url": videotag.MODEL_URL,
                 "size_bytes": videotag.MODEL_SIZE, "sha256": videotag.MODEL_SHA256}]

    def expected_path(self):
        return self.models.resolve()


class AnimeShaderImportTests(_SingleFileContract, _PackContract, unittest.TestCase):
    license_code = "license_not_accepted"

    def setUp(self) -> None:
        super().setUp()
        self.shaders = self.install / "anime4k"
        self.stack.enter_context(
            mock.patch.dict(os.environ, {"UCX_ANIME4K_SHADERS": str(self.shaders)}))

    @contextlib.contextmanager
    def fakes(self):
        archive = _zip({f"Anime4K/glsl/{name}": f"shader:{name}".encode("utf-8")
                        for name in anime._ANIME4K_REQUIRED_FILES})
        with mock.patch.object(anime, "_ANIME4K_ARCHIVE_BYTES", len(archive)), \
                mock.patch.object(anime, "_ANIME4K_ARCHIVE_SHA256", _sha(archive)):
            yield [("Anime4K_v4.0.zip", archive)]

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["shaders-source"],
            "import": ["import-shaders", "--from", str(source), *_accept(accept)],
            "check": ["shader-status"],
        }[op]
        return _run(self, anime.main, argv)

    def check_ready(self):
        with mock.patch.object(anime, "_find_mpv", return_value=str(self.temp / "mpv.exe")):
            code, _events = self.run_op("check")
        return code == 0

    def expected_files(self):
        return [{"name": "Anime4K_v4.0.zip", "url": anime._ANIME4K_ARCHIVE_URL,
                 "size_bytes": anime._ANIME4K_ARCHIVE_BYTES,
                 "sha256": anime._ANIME4K_ARCHIVE_SHA256}]

    def expected_path(self):
        return self.shaders.resolve()


# ── Multi-file VerifiedAsset packs ───────────────────────────────────────────


class ChatterboxImportTests(_PackContract, unittest.TestCase):
    license_code = "license_not_accepted"

    @contextlib.contextmanager
    def fakes(self):
        files = [(asset.filename, _content(f"chatterbox/{asset.filename}", index))
                 for index, asset in enumerate(chatterbox.MODEL_ASSETS)]
        assets = tuple(chatterbox._asset(name, len(data), _sha(data)) for name, data in files)
        with mock.patch.object(chatterbox, "MODEL_ASSETS", assets):
            yield files

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source"],
            "import": ["import-model", "--from", str(source), *_accept(accept)],
            "check": ["probe"],
        }[op]
        return _run(self, chatterbox.main, [*argv, "--model-dir", str(self.expected_path())])

    def check_ready(self):
        return self.run_op("check")[0] == 0

    def expected_files(self):
        return [{"name": asset.filename, "url": asset.url, "size_bytes": asset.size_bytes,
                 "sha256": asset.sha256} for asset in chatterbox.MODEL_ASSETS]

    def expected_path(self):
        return self.models / "chatterboxtts"


class Dia2ImportTests(_PackContract, unittest.TestCase):
    license_code = "license_not_accepted"

    @contextlib.contextmanager
    def fakes(self):
        # Dia2 and Mimi both ship model.safetensors and config.json, so the
        # phone saves the Mimi copies as "model (1).safetensors" and so on.
        dia_names = ("model.safetensors", "config.json", "tokenizer.json")
        mimi_names = ("model.safetensors", "config.json")
        dia_files = [(name, _content(f"dia2/{name}", index)) for index, name in enumerate(dia_names)]
        mimi_files = [(f"mimi/{name}", _content(f"mimi/{name}", index + len(dia_names)))
                      for index, name in enumerate(mimi_names)]
        dia_assets = tuple(dia2._asset(name, len(data), _sha(data)) for name, data in dia_files)
        mimi_assets = tuple(dia2._mimi_asset(PurePosixPath(name).name, len(data), _sha(data))
                            for name, data in mimi_files)
        with mock.patch.object(dia2, "DIA_ASSETS", dia_assets), \
                mock.patch.object(dia2, "MIMI_ASSETS", mimi_assets):
            yield dia_files + mimi_files

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source"],
            "import": ["import-model", "--from", str(source), *_accept(accept)],
            "check": ["probe"],
        }[op]
        return _run(self, dia2.main, [*argv, "--model-dir", str(self.expected_path())])

    def check_ready(self):
        return self.run_op("check")[0] == 0

    def expected_files(self):
        return (
            [{"name": asset.filename, "url": asset.url, "size_bytes": asset.size_bytes,
              "sha256": asset.sha256} for asset in dia2.DIA_ASSETS]
            + [{"name": f"mimi/{asset.filename}", "url": asset.url,
                "size_bytes": asset.size_bytes, "sha256": asset.sha256}
               for asset in dia2.MIMI_ASSETS])

    def expected_path(self):
        return self.models / "dia2tts"

    def test_mimi_files_land_in_their_subfolder(self) -> None:
        with self.fakes() as files:
            self.write_downloads(files)
            self.assertEqual(0, self.run_op("import", self.downloads)[0])
            for name, data in files:
                self.assertEqual(data, (self.expected_path() / name).read_bytes())


class ColorizeImportTests(_PackContract, unittest.TestCase):
    license_code = "license_not_accepted"

    @contextlib.contextmanager
    def fakes(self):
        assets = []
        files = []
        for index, (name, url, _size, _sha256) in enumerate(colorize.MODEL_ASSETS):
            data = _content(f"colorize/{name}", index)
            assets.append((name, url, len(data), _sha(data)))
            files.append((name, data))
        with mock.patch.object(colorize, "MODEL_ASSETS", assets):
            yield files

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source", "--tier", "classic"],
            "import": ["import-model", "--tier", "classic", "--from", str(source),
                       *_accept(accept)],
            "check": ["check-model", "--tier", "classic"],
        }[op]
        return _run(self, colorize.main, argv)

    def check_ready(self):
        return _first(self.run_op("check")[1], "model_status")["ready"]

    def expected_files(self):
        return [{"name": name, "url": url, "size_bytes": size, "sha256": sha256}
                for name, url, size, sha256 in colorize.MODEL_ASSETS]

    def expected_path(self):
        return colorize.model_dir("classic")

    def test_ddcolor_model_source_matches_pinned_constants(self) -> None:
        _code, events = _run(self, colorize.main, ["model-source", "--tier", colorize.DDCOLOR_TIER])
        event = _first(events, "model_source")
        self.assertEqual(
            [{"name": colorize.DDCOLOR_WEIGHTS, "url": colorize.DDCOLOR_WEIGHTS_URL,
              "size_bytes": colorize.DDCOLOR_WEIGHTS_SIZE,
              "sha256": colorize.DDCOLOR_WEIGHTS_SHA256}],
            event["files"])
        self.assertEqual(colorize.DDCOLOR_LICENSE, event["license"])


# ── Directory packs with their own promotion ─────────────────────────────────


class BgRemoveImportTests(_PackContract, unittest.TestCase):
    license_code = "model_license_required"
    backend = "birefnet"

    def _pack(self, files, **overrides) -> dict:
        pack = {
            "backend": self.backend,
            "modelId": "example/verified-model",
            "revision": "0123456789abcdef0123456789abcdef01234567",
            "license": "MIT",
            "licenseUrl": "https://example.invalid/license",
            "gated": False,
            "files": [{"path": name, "bytes": len(data), "sha256": _sha(data)}
                      for name, data in files],
        }
        pack.update(overrides)
        return pack

    @contextlib.contextmanager
    def fakes(self):
        files = [(name, _content(f"bgremove/{name}", index)) for index, name in
                 enumerate(("BiRefNet_config.py", "birefnet.py", "config.json", "model.safetensors"))]
        manifest = {"schemaVersion": 1, "packs": [self._pack(files)]}
        with mock.patch.object(bgremove, "_model_manifest", return_value=manifest):
            yield files

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source", "--backend", self.backend],
            "import": ["import-model", "--backend", self.backend, "--from", str(source),
                       *_accept(accept)],
            "check": ["models"],
        }[op]
        return _run(self, bgremove.main, [*argv, "--model-root", str(self.models)])

    def check_ready(self):
        events = self.run_op("check")[1]
        installed = next(event for event in events
                         if event["event"] == "matte_model" and event["name"] == self.backend)
        if not installed["installed"]:
            return False
        try:
            bgremove._verify_model_pack(self.backend, self.models)
        except bgremove.ModelPackError:
            return False
        return True

    def _manifest_files(self, pack: dict) -> list[dict]:
        return [{
            "name": item["path"],
            "url": f"https://huggingface.co/{pack['modelId']}/resolve/{pack['revision']}/{item['path']}",
            "size_bytes": item["bytes"],
            "sha256": item["sha256"],
        } for item in pack["files"]]

    def _real_pack(self, backend: str) -> dict:
        payload = json.loads((TOOLS / "bgremove" / "model-packs.json").read_text(encoding="utf-8"))
        return next(pack for pack in payload["packs"] if pack["backend"] == backend)

    def expected_files(self):
        return self._manifest_files(self._real_pack(self.backend))

    def expected_path(self):
        return (self.models / "bgremove").resolve() / self.backend

    def test_every_backend_source_matches_the_manifest(self) -> None:
        for backend in sorted(bgremove._VERIFIED_BACKENDS):
            with self.subTest(backend=backend):
                pack = self._real_pack(backend)
                _code, events = _run(self, bgremove.main, [
                    "model-source", "--backend", backend, "--model-root", str(self.models)])
                event = _first(events, "model_source")
                self.assertEqual(self._manifest_files(pack), event["files"])
                if pack["gated"]:
                    self.assertIn(pack["modelId"], event["message"])
                    self.assertIn("gated", event["message"])
                else:
                    self.assertNotIn("message", event)

    def test_file_without_a_sha256_pin_fails_closed(self) -> None:
        files = [("model.py", b"code\n"), ("model.safetensors", _content("weights", 2))]
        pack = self._pack(files)
        del pack["files"][0]["sha256"]
        pack["files"][0]["gitBlobSha1"] = "0" * 40
        with mock.patch.object(bgremove, "_model_manifest",
                               return_value={"schemaVersion": 1, "packs": [pack]}):
            self.write_downloads(files)
            _code, events = self.run_op("source")
            self.assertIsNone(_first(events, "model_source")["files"][0]["sha256"])

            code, events = self.run_op("import", self.downloads)

            self.assertNotEqual(0, code)
            self.assertEqual("model_import_mismatch", events[-1]["code"])
            self.assertIn("model.py", events[-1]["message"])
            self.assertFalse(self.expected_path().exists())


class ParakeetImportTests(_PackContract, unittest.TestCase):
    license_code = "license_acceptance_required"

    @contextlib.contextmanager
    def fakes(self):
        files = [(asset.filename, _content(f"parakeet/{asset.filename}", index))
                 for index, asset in enumerate(parakeet.MODEL_ASSETS)]
        assets = tuple(parakeet._model_asset(name, len(data), _sha(data)) for name, data in files)
        with mock.patch.object(parakeet, "MODEL_ASSETS", assets):
            yield files

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source"],
            "import": ["import-model", "--from", str(source), *_accept(accept)],
            "check": ["model-status"],
        }[op]
        return _run(self, parakeet.main, [*argv, "--model-dir", str(self.models)])

    def check_ready(self):
        return _first(self.run_op("check")[1], "model")["ready"]

    def expected_files(self):
        return [{
            "name": asset.filename,
            "url": (f"https://huggingface.co/{parakeet.MODEL_REPO}/resolve/"
                    f"{parakeet.MODEL_REVISION}/{asset.filename}"),
            "size_bytes": asset.size_bytes,
            "sha256": asset.sha256,
        } for asset in parakeet.MODEL_ASSETS]

    def expected_path(self):
        return (self.models / parakeet.MODEL_SLUG).resolve()

    def test_pins_cover_every_required_file(self) -> None:
        self.assertEqual(parakeet.REQUIRED_MODEL_FILES,
                         tuple(asset.filename for asset in parakeet.MODEL_ASSETS))

    def test_download_rejects_a_snapshot_that_does_not_match_the_pins(self) -> None:
        def snapshot_download(**kwargs):
            for name in kwargs["allow_patterns"]:
                (Path(kwargs["local_dir"]) / name).write_bytes(b"not the pinned bytes")

        hub = types.ModuleType("huggingface_hub")
        hub.snapshot_download = snapshot_download
        with mock.patch.dict(sys.modules, {"huggingface_hub": hub}):
            code, events = _run(self, parakeet.main, [
                "download-model", "--accept-license", "--model-dir", str(self.models)])

        self.assertEqual(1, code)
        self.assertEqual("model_download_failed", events[-1]["code"])
        self.assertFalse(self.expected_path().exists())


class SeedVr2ImportTests(_PackContract, unittest.TestCase):
    license_code = "license_acceptance_required"

    @contextlib.contextmanager
    def fakes(self):
        runtime_root = f"ComfyUI-SeedVR2_VideoUpscaler-{seedvr2.RUNTIME_REVISION}"
        archive = _zip({
            f"{runtime_root}/inference_cli.py": b"print('runtime')\n",
            f"{runtime_root}/src/__init__.py": b"",
        })
        model = _content("seedvr2/model", 1)
        vae = _content("seedvr2/vae", 2)
        assets = ((seedvr2.MODEL_NAME, len(model), _sha(model)),
                  (seedvr2.VAE_NAME, len(vae), _sha(vae)))
        with mock.patch.object(seedvr2, "RUNTIME_ARCHIVE_SIZE", len(archive)), \
                mock.patch.object(seedvr2, "RUNTIME_ARCHIVE_SHA256", _sha(archive)), \
                mock.patch.object(seedvr2, "MODEL_ASSETS", assets), \
                mock.patch.object(seedvr2, "TOTAL_DOWNLOAD_BYTES", len(archive) + len(model) + len(vae)):
            yield [(seedvr2.RUNTIME_ARCHIVE_NAME, archive),
                   (seedvr2.MODEL_NAME, model), (seedvr2.VAE_NAME, vae)]

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source"],
            "import": ["import-model", "--from", str(source), *_accept(accept)],
            "check": ["model-status", "--verify"],
        }[op]
        output = io.StringIO()
        with _no_network(self), mock.patch.object(seedvr2, "_PROTOCOL_STDOUT", output):
            code = seedvr2.main([*argv, "--model-dir", str(self.models)])
        return code, _events(output.getvalue())

    def check_ready(self):
        return _first(self.run_op("check")[1], "model")["ready"]

    def expected_files(self):
        files = [{
            "name": seedvr2.RUNTIME_ARCHIVE_NAME,
            "url": f"https://codeload.github.com/{seedvr2.RUNTIME_REPO}/zip/{seedvr2.RUNTIME_REVISION}",
            "size_bytes": seedvr2.RUNTIME_ARCHIVE_SIZE,
            "sha256": seedvr2.RUNTIME_ARCHIVE_SHA256,
        }]
        for name, size, sha256 in seedvr2.MODEL_ASSETS:
            files.append({
                "name": name,
                "url": (f"https://huggingface.co/{seedvr2.MODEL_REPO}/resolve/"
                        f"{seedvr2.MODEL_REVISION}/{name}?download=true"),
                "size_bytes": size,
                "sha256": sha256,
            })
        return files

    def expected_path(self):
        return (self.models / "seedvr2").resolve()

    def test_import_builds_the_same_layout_as_download(self) -> None:
        with self.fakes() as files:
            self.write_downloads(files)
            self.assertEqual(0, self.run_op("import", self.downloads)[0])
            pack = self.expected_path()
            self.assertTrue((pack / "runtime" / "inference_cli.py").is_file())
            self.assertFalse((pack / seedvr2.RUNTIME_ARCHIVE_NAME).exists())
            for name, data in files[1:]:
                self.assertEqual(data, (pack / "models" / name).read_bytes())
            marker = json.loads((pack / seedvr2.MARKER_NAME).read_text(encoding="utf-8"))
            self.assertEqual(seedvr2.RUNTIME_REVISION, marker["runtime_revision"])


class WhisperDiarizationImportTests(_PackContract, unittest.TestCase):
    license_code = "license_acceptance_required"

    @contextlib.contextmanager
    def fakes(self):
        segmentation = _content("pyannote/segmentation", 0)
        embedding = _content("pyannote/embedding", 1)
        assets = (
            diarization_pack._model_asset(
                diarization_pack.SEGMENTATION_REPO, diarization_pack.SEGMENTATION_REVISION,
                diarization_pack.SEGMENTATION_FILENAME, len(segmentation), _sha(segmentation)),
            diarization_pack._model_asset(
                diarization_pack.EMBEDDING_REPO, diarization_pack.EMBEDDING_REVISION,
                diarization_pack.EMBEDDING_FILENAME, len(embedding), _sha(embedding)),
        )
        with mock.patch.object(diarization_pack, "MODEL_ASSETS", assets), \
                mock.patch.object(whisper, "MODEL_ASSETS", assets):
            yield [(diarization_pack.SEGMENTATION_FILENAME, segmentation),
                   (diarization_pack.EMBEDDING_FILENAME, embedding)]

    def download_name(self, name):
        # Both upstream files are pytorch_model.bin, so the second one is
        # saved as "pytorch_model (1).bin".
        return diarization_pack.UPSTREAM_FILENAME

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["model-source"],
            "import": ["import-model", "--from", str(source), *_accept(accept)],
            "check": ["model-status"],
        }[op]
        output = io.StringIO()
        code = 0
        with _no_network(self), contextlib.redirect_stdout(output), \
                mock.patch.object(sys, "argv", [
                    "sidecar.py", *argv, "--diarization-model-dir", str(self.models)]):
            try:
                whisper.main()
            except SystemExit as exc:
                code = exc.code if isinstance(exc.code, int) else 1
        return code, _events(output.getvalue())

    def check_ready(self):
        return _first(self.run_op("check")[1], "model")["ready"]

    def expected_files(self):
        return [{
            "name": asset.filename,
            "url": f"https://huggingface.co/{repo}/resolve/{revision}/pytorch_model.bin",
            "size_bytes": asset.size_bytes,
            "sha256": asset.sha256,
        } for asset, repo, revision in (
            (diarization_pack.SEGMENTATION_ASSET, diarization_pack.SEGMENTATION_REPO,
             diarization_pack.SEGMENTATION_REVISION),
            (diarization_pack.EMBEDDING_ASSET, diarization_pack.EMBEDDING_REPO,
             diarization_pack.EMBEDDING_REVISION),
        )]

    def expected_path(self):
        return (self.models / diarization_pack.PACK_ID).resolve()

    def test_source_says_which_file_is_gated(self) -> None:
        event = _first(self.run_op("source")[1], "model_source")
        self.assertIn(diarization_pack.SEGMENTATION_REPO, event["message"])
        self.assertIn("gated", event["message"])
        self.assertIn(diarization_pack.EMBEDDING_REPO, event["message"])

    def test_import_writes_the_local_pipeline_config(self) -> None:
        with self.fakes() as files:
            self.write_downloads(files)
            self.assertEqual(0, self.run_op("import", self.downloads)[0])
            pack = self.expected_path()
            self.assertEqual(diarization_pack.LOCAL_CONFIG,
                             (pack / diarization_pack.CONFIG_FILENAME).read_text(encoding="utf-8"))
            self.assertEqual((True, "ready"), diarization_pack.validate_pack(pack))


class GainmapRuntimeImportTests(_PackContract, unittest.TestCase):
    license_code = "license_consent_required"

    @staticmethod
    def _fake_run(command, timeout=300):
        output = {
            "--version": "vips-8.18.3",
            "uhdrload": "load a uhdr image",
            "uhdrsave": "save image in UltraHDR format",
            "help": "Version: 1.4.2 (test)",
        }[command[1]]
        return subprocess.CompletedProcess(command, 0, stdout=output, stderr="")

    def setUp(self) -> None:
        super().setUp()
        self.runtime = self.install / "gainmap-runtime"
        environment = {key: value for key, value in os.environ.items()
                       if key not in ("UCX_VIPS_PATH", "UCX_AVIFGAINMAPUTIL_PATH")}
        environment["UCX_GAINMAP_RUNTIME"] = str(self.runtime)
        self.stack.enter_context(mock.patch.dict(os.environ, environment, clear=True))
        # Never run a real binary: probe sees only the files the import installed.
        self.stack.enter_context(mock.patch.object(gainmap.shutil, "which", return_value=None))
        self.stack.enter_context(mock.patch.object(gainmap, "_run", self._fake_run))

    @contextlib.contextmanager
    def fakes(self):
        prefix = "vips-dev-8.18/"
        vips = _zip({prefix + "bin/vips.exe": b"vips", prefix + "bin/vipsheader.exe": b"header",
                     prefix + "bin/libuhdr.dll": b"uhdr", prefix + "LICENSE": b"license"})
        avif = _zip({"avifgainmaputil.exe": b"avif", "licenses/libavif-LICENSE.txt": b"license"})
        manifest = {
            "schemaVersion": 1,
            "runtimeVersion": "1.4.2+vips8.18.3",
            "artifacts": [
                {"id": "libvips", "version": "8.18.3", "license": "LGPL-2.1-or-later",
                 "url": "https://example.invalid/download/vips-dev-x64-all-test.zip",
                 "bytes": len(vips), "sha256": _sha(vips), "archivePrefix": prefix},
                {"id": "avifgainmaputil", "version": "1.4.2", "license": "BSD-2-Clause",
                 "url": "https://example.invalid/download/gainmap-runtime-test.zip",
                 "bytes": len(avif), "sha256": _sha(avif)},
            ],
        }
        with mock.patch.object(gainmap, "_manifest", return_value=manifest):
            yield [("vips-dev-x64-all-test.zip", vips), ("gainmap-runtime-test.zip", avif)]

    def run_op(self, op, source=None, accept=True):
        argv = {
            "source": ["runtime-source"],
            "import": ["import-runtime", "--from", str(source),
                       *_accept(accept, "--accept-licenses")],
            "check": ["probe"],
        }[op]
        return _run(self, gainmap.main, argv)

    def check_ready(self):
        return self.run_op("check")[0] == 0

    def expected_files(self):
        manifest = json.loads((TOOLS / "gainmap" / "runtime.bundle.json").read_text(encoding="utf-8"))
        return [{"name": artifact["url"].rsplit("/", 1)[-1], "url": artifact["url"],
                 "size_bytes": artifact["bytes"], "sha256": artifact["sha256"]}
                for artifact in manifest["artifacts"]]

    def expected_path(self):
        return self.runtime.resolve()

    def test_import_accepts_the_singular_license_flag(self) -> None:
        args = gainmap.build_parser().parse_args(
            ["import-runtime", "--from", "x", "--accept-license"])
        self.assertTrue(args.accept_licenses)


# ── Shared helper ────────────────────────────────────────────────────────────


class ImportHelperTests(unittest.TestCase):
    def setUp(self) -> None:
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.temp = Path(temp.name)
        self.root = self.temp / "models"
        self.source = self.temp / "downloads"
        self.source.mkdir()
        self.data = {name: _content(name, index)
                     for index, name in enumerate(("a.bin", "b.json", "sub/c.bin"))}
        self.assets = [(name, _fake(f"pack/{name}", PurePosixPath(name).name, data))
                       for name, data in self.data.items()]

    def _write(self, folder: Path, **overrides: bytes) -> None:
        for name, data in self.data.items():
            path = folder / PurePosixPath(name).name
            path.write_bytes(overrides.get(PurePosixPath(name).stem, data))

    def _import(self, source: Path | None = None, accept: bool = True):
        with _no_network(self):
            return ucx_assets.import_verified(
                self.root, self.assets, source or self.source, accept_license=accept)

    def test_folder_import_installs_every_file_under_its_pack_path(self) -> None:
        self._write(self.source)
        installed = self._import()
        self.assertEqual([self.root / PurePosixPath(name) for name in self.data], installed)
        for name, data in self.data.items():
            self.assertEqual(data, (self.root / PurePosixPath(name)).read_bytes())

    def test_import_works_under_the_inference_network_guard(self) -> None:
        self._write(self.source)
        with mock.patch.object(socket, "create_connection", socket.create_connection), \
                mock.patch.object(socket.socket, "connect", socket.socket.connect), \
                mock.patch.dict(os.environ, {}):
            ucx_assets.enforce_offline()
            ucx_assets.import_verified(self.root, self.assets, self.source, accept_license=True)
        self.assertEqual(self.data["a.bin"], (self.root / "a.bin").read_bytes())

    def test_license_is_checked_before_any_file_is_read(self) -> None:
        with mock.patch.object(ucx_assets, "_locate_import_files") as locate:
            with self.assertRaises(ucx_assets.LicenseNotAccepted):
                self._import(accept=False)
        locate.assert_not_called()

    def test_missing_files_are_all_named(self) -> None:
        (self.source / "a.bin").write_bytes(self.data["a.bin"])
        with self.assertRaises(ucx_assets.ImportMissing) as raised:
            self._import()
        self.assertEqual(["b.json", "sub/c.bin"], raised.exception.names)
        self.assertIn("b.json", str(raised.exception))
        self.assertIn("sub/c.bin", str(raised.exception))
        self.assertFalse(self.root.exists() and any(self.root.rglob("*.part")))

    def test_wrong_size_under_the_exact_name_is_reported_as_a_size_mismatch(self) -> None:
        self._write(self.source, b=b"{}")
        with self.assertRaises(ucx_assets.ImportMismatch) as raised:
            self._import()
        self.assertEqual("b.json", raised.exception.name)
        self.assertIn("size", str(raised.exception))

    def test_mismatch_leaves_the_installed_pack_byte_for_byte(self) -> None:
        self._write(self.source)
        self._import()
        before = {path: path.read_bytes() for path in self.root.rglob("*") if path.is_file()}
        bad = self.temp / "bad"
        bad.mkdir()
        self._write(bad, c=bytes(reversed(self.data["sub/c.bin"])))

        with self.assertRaises(ucx_assets.ImportMismatch) as raised:
            self._import(bad)

        self.assertIn("SHA-256", str(raised.exception))
        after = {path: path.read_bytes() for path in self.root.rglob("*") if path.is_file()}
        self.assertEqual(before, after)

    def test_only_files_of_a_pinned_size_are_hashed(self) -> None:
        self._write(self.source)
        for index in range(5):
            (self.source / f"other-{index}.bin").write_bytes(b"z" * (1000 + index))
        hashed: list[str] = []
        original = ucx_assets._copy_and_hash

        def recording(source, *args, **kwargs):
            hashed.append(source.name)
            return original(source, *args, **kwargs)

        with mock.patch.object(ucx_assets, "_copy_and_hash", recording):
            self._import()
        self.assertEqual(["a.bin", "b.json", "c.bin"], hashed)

    def test_renamed_duplicate_is_found_by_size_and_digest(self) -> None:
        self._write(self.source)
        (self.source / "b.json").rename(self.source / "b (1).json")
        (self.source / "b.json").write_bytes(bytes(reversed(self.data["b.json"])))
        self._import()
        self.assertEqual(self.data["b.json"], (self.root / "b.json").read_bytes())

    def test_single_file_source_is_used_whatever_its_name(self) -> None:
        data = _content("single", 4)
        asset = _fake("single", "weights.onnx", data)
        renamed = self.source / "weights (3).bin"
        renamed.write_bytes(data)
        with _no_network(self):
            (installed,) = ucx_assets.import_verified(
                self.root, [asset], renamed, accept_license=True)
        self.assertEqual(self.root / "weights.onnx", installed)
        self.assertEqual(data, installed.read_bytes())

    def test_failed_promotion_rolls_every_file_back(self) -> None:
        self.root.mkdir()
        staged = []
        for name in ("a.bin", "b.bin"):
            (self.root / name).write_bytes(b"old " + name.encode("ascii"))
            part = self.root / f".{name}-test.part"
            part.write_bytes(b"new " + name.encode("ascii"))
            staged.append((name, part))
        original = os.replace
        calls = {"count": 0}

        def flaky(source, destination):
            calls["count"] += 1
            # Call 4 moves the second staged file into place.
            if calls["count"] == 4:
                raise OSError("disk went away")
            return original(source, destination)

        with mock.patch.object(ucx_assets.os, "replace", flaky), self.assertRaises(OSError):
            ucx_assets.promote_staged(self.root, staged)
        ucx_assets.discard_staged(staged)

        self.assertEqual(b"old a.bin", (self.root / "a.bin").read_bytes())
        self.assertEqual(b"old b.bin", (self.root / "b.bin").read_bytes())
        self.assertEqual(["a.bin", "b.bin"], sorted(path.name for path in self.root.iterdir()))

    def test_describe_asset_reports_the_display_fields(self) -> None:
        asset = _fake("x", "x.bin", b"abc", "https://example.invalid/dl/x.bin")
        self.assertEqual(
            {"name": "renamed/x.bin", "url": "https://example.invalid/dl/x.bin",
             "size_bytes": 3, "sha256": _sha(b"abc")},
            ucx_assets.describe_asset(asset, "renamed/x.bin"))


if __name__ == "__main__":
    unittest.main()
