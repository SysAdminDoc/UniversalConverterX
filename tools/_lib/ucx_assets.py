"""Pinned, consent-gated downloads for UCX model and binary assets."""
from __future__ import annotations

import hashlib
import os
import socket
import tempfile
import time
import urllib.parse
import urllib.request
from dataclasses import dataclass
from pathlib import Path, PurePosixPath
from typing import Callable, Iterable, Sequence, Union


_ORIGINAL_CREATE_CONNECTION = socket.create_connection
_ORIGINAL_SOCKET_CONNECT = socket.socket.connect


class AssetError(RuntimeError):
    """Base error for a verified asset operation."""


class LicenseNotAccepted(AssetError):
    """Raised before network access when the asset license was not accepted."""


class IntegrityError(AssetError):
    """Raised when a downloaded or cached asset fails exact validation."""


class NetworkDisabled(AssetError):
    """Raised when an inference process attempts undeclared network access."""


class ImportMissing(AssetError):
    """Raised when a local import source lacks one or more pack files."""

    def __init__(self, names: Sequence[str], detail: str = "") -> None:
        self.names = list(names)
        message = "The import source is missing " + ", ".join(self.names) + "."
        super().__init__(f"{message} {detail}".strip())


class ImportMismatch(AssetError):
    """Raised when a local import file is not the pinned file."""

    def __init__(self, name: str, detail: str) -> None:
        self.name = name
        super().__init__(f"{name} does not match the pinned file: {detail}")


@dataclass(frozen=True)
class VerifiedAsset:
    asset_id: str
    filename: str
    url: str
    size_bytes: int
    sha256: str
    license: str

    def __post_init__(self) -> None:
        digest = self.sha256.lower()
        if (
            not self.asset_id
            or Path(self.filename).name != self.filename
            or not self.url.startswith("https://")
            or self.size_bytes <= 0
            or len(digest) != 64
            or any(char not in "0123456789abcdef" for char in digest)
            or not self.license
        ):
            raise ValueError(f"Invalid verified asset metadata: {self.asset_id!r}")


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as stream:
        for chunk in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def validate_asset(path: Path, asset: VerifiedAsset) -> None:
    if not path.is_file():
        raise IntegrityError(f"Verified asset is not installed: {asset.asset_id}")
    actual_size = path.stat().st_size
    if actual_size != asset.size_bytes:
        raise IntegrityError(
            f"{asset.asset_id} size mismatch: expected {asset.size_bytes}, got {actual_size}")
    actual_hash = sha256_file(path)
    if actual_hash.lower() != asset.sha256.lower():
        raise IntegrityError(
            f"{asset.asset_id} SHA-256 mismatch: expected {asset.sha256}, got {actual_hash}")


def cached_asset(root: Path, asset: VerifiedAsset) -> Path | None:
    path = root / asset.filename
    try:
        validate_asset(path, asset)
    except IntegrityError:
        return None
    return path


def download_verified(
    root: Path,
    asset: VerifiedAsset,
    *,
    accept_license: bool,
    progress: Callable[[int, int], None] | None = None,
) -> Path:
    """Download to a private staging file, validate, then atomically promote."""
    root.mkdir(parents=True, exist_ok=True)
    installed = cached_asset(root, asset)
    if installed is not None:
        return installed
    if not accept_license:
        raise LicenseNotAccepted(
            f"Accept {asset.license} before downloading {asset.asset_id}.")

    descriptor, temporary_name = tempfile.mkstemp(
        prefix=f".{asset.filename}-", suffix=".part", dir=root)
    os.close(descriptor)
    temporary = Path(temporary_name)
    try:
        request = urllib.request.Request(
            asset.url, headers={"User-Agent": "UniversalConverterX/verified-assets"})
        downloaded = 0
        previous_create_connection = socket.create_connection
        previous_socket_connect = socket.socket.connect
        try:
            # Explicit verified downloads are the sole exception to the
            # inference process network guard.
            socket.create_connection = _ORIGINAL_CREATE_CONNECTION
            socket.socket.connect = _ORIGINAL_SOCKET_CONNECT
            with urllib.request.urlopen(request, timeout=300) as response, temporary.open("wb") as output:
                while True:
                    chunk = response.read(1024 * 1024)
                    if not chunk:
                        break
                    output.write(chunk)
                    downloaded += len(chunk)
                    if progress is not None:
                        progress(downloaded, asset.size_bytes)
                output.flush()
                os.fsync(output.fileno())
        finally:
            socket.create_connection = previous_create_connection
            socket.socket.connect = previous_socket_connect
        validate_asset(temporary, asset)
        destination = root / asset.filename
        os.replace(temporary, destination)
        return destination
    finally:
        temporary.unlink(missing_ok=True)


# An import entry is an asset installed under its own filename, or a
# (relative posix path, asset) pair for packs with subfolders.
ImportEntry = Union[VerifiedAsset, tuple[str, VerifiedAsset]]
ImportProgress = Callable[[str, float], None]


def describe_asset(asset: VerifiedAsset, name: str | None = None) -> dict:
    """Return the display record for one downloadable pack file."""
    return {
        "name": name or asset.filename,
        "url": asset.url,
        "size_bytes": asset.size_bytes,
        "sha256": asset.sha256.lower(),
    }


def _import_entries(assets: Iterable[ImportEntry]) -> list[tuple[str, VerifiedAsset]]:
    entries: list[tuple[str, VerifiedAsset]] = []
    for item in assets:
        relative, asset = item if isinstance(item, tuple) else (item.filename, item)
        pure = PurePosixPath(relative)
        if not relative or pure.is_absolute() or ".." in pure.parts or ":" in relative:
            raise ValueError(f"Unsafe import destination: {relative!r}")
        entries.append((pure.as_posix(), asset))
    if not entries:
        raise ValueError("An import needs at least one pack file.")
    return entries


def _url_filename(url: str) -> str:
    return urllib.parse.unquote(urllib.parse.urlsplit(url).path.rsplit("/", 1)[-1])


def _listed_files(folder: Path) -> list[Path]:
    if not folder.is_dir():
        return []
    return sorted((item for item in folder.iterdir() if item.is_file()), key=lambda p: p.name.lower())


def _locate_import_files(
    source: Path, entries: list[tuple[str, VerifiedAsset]],
) -> list[tuple[str, VerifiedAsset, list[Path]]]:
    """Find candidate files by exact name, then by exact size. Never hashes."""
    names = [relative for relative, _asset in entries]
    if source.is_file():
        if len(entries) == 1:
            relative, asset = entries[0]
            size = source.stat().st_size
            if size != asset.size_bytes:
                raise ImportMismatch(
                    relative, f"the size is {size} bytes, expected {asset.size_bytes} bytes.")
            return [(relative, asset, [source])]
        # A file picked from a multi-file download folder stands for that folder.
        source = source.parent
    if not source.is_dir():
        raise ImportMissing(names, f"{source} is not a file or folder.")

    folders = [source] + sorted({
        source / PurePosixPath(relative).parent
        for relative in names if PurePosixPath(relative).parent != PurePosixPath(".")
    })
    sizes: dict[Path, int] = {}
    for folder in folders:
        for path in _listed_files(folder):
            sizes[path] = path.stat().st_size

    expected_sizes = {asset.size_bytes for _relative, asset in entries}
    located: list[tuple[str, VerifiedAsset, list[Path]]] = []
    missing: list[str] = []
    wrong_size: list[tuple[str, str]] = []
    for relative, asset in entries:
        exact: list[Path] = []
        for name in (relative, PurePosixPath(relative).name, asset.filename, _url_filename(asset.url)):
            path = source / name
            if name and path not in exact and path.is_file():
                exact.append(path)
        candidates = [path for path in exact if path.stat().st_size == asset.size_bytes]
        candidates += [
            path for path, size in sizes.items()
            if size == asset.size_bytes and path not in candidates
        ]
        # A same-named file that fits another pack file (two pytorch_model.bin
        # downloads, say) belongs to that file, so this one is still missing.
        own = [path for path in exact if path.stat().st_size not in expected_sizes]
        if candidates:
            located.append((relative, asset, candidates))
        elif own:
            size = own[0].stat().st_size
            wrong_size.append(
                (relative, f"the size is {size} bytes, expected {asset.size_bytes} bytes."))
        else:
            missing.append(relative)
    if missing:
        raise ImportMissing(missing)
    if wrong_size:
        raise ImportMismatch(*wrong_size[0])
    return located


def _copy_and_hash(source: Path, staged: Path, limit: int, on_bytes: Callable[[int], None]) -> tuple[int, str]:
    digest = hashlib.sha256()
    copied = 0
    with source.open("rb") as reader, staged.open("wb") as writer:
        while True:
            chunk = reader.read(min(1024 * 1024, limit + 1 - copied))
            if not chunk:
                break
            writer.write(chunk)
            digest.update(chunk)
            copied += len(chunk)
            on_bytes(copied)
            if copied > limit:
                break
        writer.flush()
        os.fsync(writer.fileno())
    return copied, digest.hexdigest()


def discard_staged(staged: Iterable[tuple[str, Path]]) -> None:
    for _relative, path in staged:
        path.unlink(missing_ok=True)


def stage_import(
    source: Path,
    assets: Iterable[ImportEntry],
    staging_root: Path,
    *,
    progress: ImportProgress | None = None,
) -> list[tuple[str, Path]]:
    """Copy and verify every pack file into `.part` files under staging_root.

    Nothing is installed here. Each staged file is hashed as it is written, so
    the verified bytes are exactly the bytes later promoted. On any failure all
    staged files are removed.
    """
    entries = _import_entries(assets)
    located = _locate_import_files(Path(source), entries)
    total = sum(asset.size_bytes for _relative, asset, _candidates in located) or 1
    staged: list[tuple[str, Path]] = []
    done = 0
    last = {"fraction": -1.0, "time": 0.0}

    def report(stage: str, fraction: float, force: bool = False) -> None:
        if progress is None:
            return
        now = time.monotonic()
        if force or fraction - last["fraction"] >= 0.01 or now - last["time"] >= 1.0:
            last["fraction"], last["time"] = fraction, now
            progress(stage, min(1.0, fraction))

    try:
        for relative, asset, candidates in located:
            folder = staging_root / PurePosixPath(relative).parent
            folder.mkdir(parents=True, exist_ok=True)
            accepted: Path | None = None
            failure = ""
            for candidate in candidates:
                descriptor, name = tempfile.mkstemp(
                    prefix=f".{PurePosixPath(relative).name}-", suffix=".part", dir=folder)
                os.close(descriptor)
                part = Path(name)
                stage = f"Verifying {relative}"
                report(stage, done / total, force=True)
                try:
                    copied, digest = _copy_and_hash(
                        candidate, part, asset.size_bytes,
                        lambda count, stage=stage: report(stage, (done + count) / total))
                except BaseException:
                    part.unlink(missing_ok=True)
                    raise
                if copied == asset.size_bytes and digest == asset.sha256.lower():
                    accepted = part
                    break
                part.unlink(missing_ok=True)
                failure = (
                    f"the size is {copied} bytes, expected {asset.size_bytes} bytes."
                    if copied != asset.size_bytes else
                    f"the SHA-256 is {digest}, expected {asset.sha256.lower()}.")
            if accepted is None:
                raise ImportMismatch(relative, failure)
            staged.append((relative, accepted))
            done += asset.size_bytes
        report("Verified", 1.0, force=True)
        return staged
    except BaseException:
        discard_staged(staged)
        raise


def promote_staged(root: Path, staged: Sequence[tuple[str, Path]]) -> list[Path]:
    """Replace each destination with its verified staged file, all or nothing."""
    replaced: list[tuple[Path, Path | None]] = []
    stamp = f"{os.getpid()}-{time.monotonic_ns()}"
    try:
        for relative, part in staged:
            destination = root / PurePosixPath(relative)
            destination.parent.mkdir(parents=True, exist_ok=True)
            backup: Path | None = None
            if destination.exists():
                backup = destination.with_name(f".{destination.name}.{stamp}.previous")
                os.replace(destination, backup)
            try:
                os.replace(part, destination)
            except BaseException:
                if backup is not None:
                    os.replace(backup, destination)
                raise
            replaced.append((destination, backup))
    except BaseException:
        for destination, backup in reversed(replaced):
            if backup is not None:
                os.replace(backup, destination)
            else:
                destination.unlink(missing_ok=True)
        raise
    for _destination, backup in replaced:
        if backup is not None:
            backup.unlink(missing_ok=True)
    return [destination for destination, _backup in replaced]


def import_verified(
    root: Path,
    assets: Iterable[ImportEntry],
    source: Path,
    *,
    accept_license: bool,
    progress: ImportProgress | None = None,
) -> list[Path]:
    """Install a pinned pack from local files with no network access."""
    entries = _import_entries(assets)
    if not accept_license:
        raise LicenseNotAccepted(
            f"Accept {entries[0][1].license} before importing {entries[0][1].asset_id}.")
    root.mkdir(parents=True, exist_ok=True)
    staged = stage_import(source, entries, root, progress=progress)
    try:
        return promote_staged(root, staged)
    finally:
        discard_staged(staged)


def enforce_offline() -> None:
    """Disable Python socket creation for the remainder of an inference process."""
    os.environ["HF_HUB_OFFLINE"] = "1"
    os.environ["TRANSFORMERS_OFFLINE"] = "1"
    os.environ["DIFFUSERS_OFFLINE"] = "1"

    def denied(*_args, **_kwargs):
        raise NetworkDisabled(
            "Network access is disabled during inference. Install a consent-gated verified asset first.")

    socket.create_connection = denied
    socket.socket.connect = denied
