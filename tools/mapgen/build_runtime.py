#!/usr/bin/env python3
"""
Build the self-contained Windows x64 Python runtime zip for the TarkovPriceOverlay
HD map generator.

Runnable on Linux, macOS or Windows (needs Python 3.10+ and either `pip` or `uv`
on PATH). Produces:
  <out-dir>/TarkovPriceOverlay-mapgen-runtime-win-x64-<version>.zip
  <out-dir>/TarkovPriceOverlay-mapgen-runtime-win-x64-<version>.zip.sha256

All packages are pinned binary wheels for CPython 3.12 win_amd64 (no compilation).
fmod_toolkit / pyfmodex are intentionally omitted because fmod_toolkit bundles
proprietary Firelight fmod.dll (only used for Unity AudioClip decoding, which
the map generator never uses); a tiny stub module satisfies UnityPy's import.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
import urllib.request
import zipfile
from pathlib import Path

RUNTIME_VERSION = "v1"
PYTHON_VERSION = "3.12.10"
PYTHON_EMBED_URL = f"https://www.python.org/ftp/python/{PYTHON_VERSION}/python-{PYTHON_VERSION}-embed-amd64.zip"
PYTHON_EMBED_SHA256 = "4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3"
ZIP_FIXED_TIME = (2026, 1, 1, 0, 0, 0)

# Exact pinned versions (direct + transitive) for CPython 3.12 win_amd64.
# Every package here has an OSI-approved redistributable license.
PINNED_PACKAGES: list[tuple[str, str, str]] = [
    ("UnityPy", "1.25.2", "MIT"),
    ("moderngl", "5.13.0", "MIT"),
    ("glcontext", "3.3.0", "MIT"),
    ("numpy", "2.6.0", "BSD-3-Clause"),
    ("pillow", "13.0.0", "MIT-CMU"),
    ("scipy", "1.18.1", "BSD-3-Clause"),
    ("texture2ddecoder", "1.0.6", "MIT"),
    ("lz4", "4.4.5", "BSD-3-Clause"),
    ("brotli", "1.2.1", "MIT"),
    ("etcpak", "0.9.15", "MIT"),
    ("astc-encoder-py", "0.1.12", "MIT"),
    ("archspec", "0.2.9", "Apache-2.0 OR MIT"),
    ("fsspec", "2026.9.0", "BSD-3-Clause"),
    ("attrs", "26.1.0", "MIT"),
]

FMOD_STUB = '''"""Stub for fmod_toolkit so UnityPy.export imports without proprietary fmod.dll."""


def raw_to_wav(*args, **kwargs):
    raise RuntimeError("AudioClip decoding (fmod_toolkit) is not included in the map generator runtime.")
'''


def sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        while True:
            chunk = f.read(1 << 16)
            if not chunk:
                break
            h.update(chunk)
    return h.hexdigest()


def find_pip_cmd() -> list[str]:
    check = subprocess.run([sys.executable, "-m", "pip", "--version"], capture_output=True)
    if check.returncode == 0:
        return [sys.executable, "-m", "pip"]
    uv = shutil.which("uv")
    if uv:
        return [uv, "tool", "run", "--from", "pip", "pip"]
    raise RuntimeError("Neither 'python -m pip' nor 'uv' is available on PATH.")


def download_python_embed(cache_dir: Path) -> Path:
    dest = cache_dir / f"python-{PYTHON_VERSION}-embed-amd64.zip"
    if dest.exists() and sha256_file(dest) == PYTHON_EMBED_SHA256:
        print(f"Using cached {dest.name}")
        return dest
    print(f"Downloading {PYTHON_EMBED_URL} ...")
    tmp = dest.with_suffix(".zip.part")
    urllib.request.urlretrieve(PYTHON_EMBED_URL, tmp)
    got = sha256_file(tmp)
    if got != PYTHON_EMBED_SHA256:
        tmp.unlink(missing_ok=True)
        raise RuntimeError(
            f"SHA-256 mismatch for {dest.name}: expected {PYTHON_EMBED_SHA256}, got {got}"
        )
    tmp.replace(dest)
    return dest


def download_wheels(wheels_dir: Path) -> list[Path]:
    wheels_dir.mkdir(parents=True, exist_ok=True)
    pip_cmd = find_pip_cmd()
    specs = [f"{name}=={ver}" for name, ver, _ in PINNED_PACKAGES]
    cmd = [
        *pip_cmd,
        "download",
        "--only-binary=:all:",
        "--no-deps",
        "--platform", "win_amd64",
        "--python-version", "3.12",
        "--implementation", "cp",
        "-d", str(wheels_dir),
        *specs,
    ]
    print("Downloading pinned win_amd64 wheels...")
    subprocess.run(cmd, check=True)
    wheels = sorted(wheels_dir.glob("*.whl"))
    non_wheels = [p for p in wheels_dir.iterdir() if p.is_file() and p.suffix != ".whl"]
    if non_wheels:
        raise RuntimeError(f"Unexpected non-wheel downloads: {[p.name for p in non_wheels]}")
    if len(wheels) != len(PINNED_PACKAGES):
        raise RuntimeError(
            f"Expected {len(PINNED_PACKAGES)} wheels, found {len(wheels)}: {[w.name for w in wheels]}"
        )
    return wheels


def should_skip_wheel_member(rel_posix: str) -> bool:
    parts = rel_posix.split("/")
    lower_parts = [p.lower() for p in parts]
    # Always preserve dist-info metadata and license/notice files.
    if lower_parts[0].endswith(".dist-info"):
        return False
    fname = lower_parts[-1]
    if "license" in fname or "copying" in fname or "notice" in fname:
        return False
    if "__pycache__" in lower_parts:
        return True
    if fname.endswith((".pyc", ".pyo")):
        return True
    # Strip unit test suites and documentation directories inside packages.
    for seg in lower_parts[:-1]:
        if seg in ("tests", "test", "docs", "doc"):
            return True
    # Strip stray nested wheel metadata file if any.
    if fname.endswith(".whl"):
        return True
    return False


def unpack_wheels(wheels: list[Path], site_packages: Path) -> None:
    site_packages.mkdir(parents=True, exist_ok=True)
    for whl in wheels:
        with zipfile.ZipFile(whl, "r") as zf:
            for info in zf.infolist():
                if info.is_dir():
                    continue
                rel = info.filename.replace("\\", "/").lstrip("/")
                if ".." in rel.split("/"):
                    raise RuntimeError(f"Unsafe path in wheel {whl.name}: {info.filename}")
                if should_skip_wheel_member(rel):
                    continue
                dest = site_packages / rel
                dest.parent.mkdir(parents=True, exist_ok=True)
                with zf.open(info, "r") as src, dest.open("wb") as dst:
                    shutil.copyfileobj(src, dst)


def patch_pth(stage_dir: Path) -> None:
    pth_files = list(stage_dir.glob("python*._pth"))
    if len(pth_files) != 1:
        raise RuntimeError(f"Expected 1 ._pth file, found {pth_files}")
    pth = pth_files[0]
    lines = [
        f"python{PYTHON_VERSION.split('.')[0]}{PYTHON_VERSION.split('.')[1]}.zip",
        ".",
        "Lib/site-packages",
        "",
        "# Enable site so Lib/site-packages works consistently",
        "import site",
        "",
    ]
    pth.write_text("\n".join(lines), encoding="utf-8")


def write_metadata(stage_dir: Path) -> None:
    meta = {
        "runtimeVersion": RUNTIME_VERSION,
        "pythonVersion": PYTHON_VERSION,
        "platform": "win-x64",
        "packages": {name: ver for name, ver, _ in PINNED_PACKAGES},
    }
    (stage_dir / "runtime.json").write_text(
        json.dumps(meta, indent=2, sort_keys=True) + "\n", encoding="utf-8"
    )

    lines = [
        "TarkovPriceOverlay Map Generator Runtime — Third-Party Licenses",
        "================================================================",
        "",
        f"CPython {PYTHON_VERSION} (Windows embeddable package): PSF-2.0 (see LICENSE.txt)",
        "",
        "Bundled Python packages (full license texts are in Lib/site-packages/*.dist-info/):",
    ]
    for name, ver, lic in PINNED_PACKAGES:
        lines.append(f"  - {name} {ver}: {lic}")
    lines.append("")
    lines.append(
        "Note: fmod_toolkit and pyfmodex are intentionally omitted (AudioClip decoding is unused "
        "by the map generator, avoiding redistribution of proprietary fmod.dll)."
    )
    (stage_dir / "THIRD-PARTY-LICENSES.txt").write_text("\n".join(lines) + "\n", encoding="utf-8")


def write_deterministic_zip(stage_dir: Path, out_zip: Path) -> tuple[int, int]:
    out_zip.parent.mkdir(parents=True, exist_ok=True)
    tmp_zip = out_zip.with_suffix(".zip.part")
    files = sorted(p for p in stage_dir.rglob("*") if p.is_file())
    unpacked_bytes = 0
    with zipfile.ZipFile(tmp_zip, "w", compression=zipfile.ZIP_DEFLATED, compresslevel=6) as zf:
        for f in files:
            rel = f.relative_to(stage_dir).as_posix()
            data = f.read_bytes()
            unpacked_bytes += len(data)
            zi = zipfile.ZipInfo(filename=rel, date_time=ZIP_FIXED_TIME)
            zi.compress_type = zipfile.ZIP_DEFLATED
            zi.external_attr = 0o644 << 16
            zf.writestr(zi, data)
    tmp_zip.replace(out_zip)
    return len(files), unpacked_bytes


def main() -> int:
    ap = argparse.ArgumentParser(description="Build the Windows x64 mapgen Python runtime zip.")
    ap.add_argument(
        "--out-dir",
        default="dist-mapgen-runtime",
        help="Directory to write the runtime zip and .sha256 file.",
    )
    ap.add_argument(
        "--cache-dir",
        default="",
        help="Optional cache directory for downloaded Python embeddable zip and wheels.",
    )
    args = ap.parse_args()

    out_dir = Path(args.out_dir).resolve()
    zip_name = f"TarkovPriceOverlay-mapgen-runtime-win-x64-{RUNTIME_VERSION}.zip"
    out_zip = out_dir / zip_name

    with tempfile.TemporaryDirectory(prefix="mapgen-rt-build-") as td:
        tmp = Path(td)
        cache_dir = Path(args.cache_dir).resolve() if args.cache_dir else tmp / "cache"
        cache_dir.mkdir(parents=True, exist_ok=True)
        wheels_dir = cache_dir / f"wheels-cp312-{RUNTIME_VERSION}"
        stage_dir = tmp / "stage"
        stage_dir.mkdir()

        py_zip = download_python_embed(cache_dir)
        print(f"Unpacking {py_zip.name}...")
        with zipfile.ZipFile(py_zip, "r") as zf:
            zf.extractall(stage_dir)

        # Clean up any stale wheels if reusing cache_dir, then download exact pinned set.
        if wheels_dir.exists():
            shutil.rmtree(wheels_dir)
        wheels = download_wheels(wheels_dir)

        site_packages = stage_dir / "Lib" / "site-packages"
        print("Unpacking wheels into Lib/site-packages (stripping tests/docs/__pycache__)...")
        unpack_wheels(wheels, site_packages)

        # Add minimal fmod_toolkit stub so UnityPy.export imports without proprietary fmod.dll.
        stub_dir = site_packages / "fmod_toolkit"
        stub_dir.mkdir(parents=True, exist_ok=True)
        (stub_dir / "__init__.py").write_text(FMOD_STUB, encoding="utf-8")

        patch_pth(stage_dir)
        write_metadata(stage_dir)

        print(f"Creating {out_zip} ...")
        file_count, unpacked_bytes = write_deterministic_zip(stage_dir, out_zip)

    zip_bytes = out_zip.stat().st_size
    digest = sha256_file(out_zip)
    sha_file = out_zip.with_suffix(".zip.sha256")
    sha_file.write_text(f"{digest}  {zip_name}\n", encoding="utf-8")

    print("")
    print(f"Built:     {out_zip}")
    print(f"SHA-256:   {digest}")
    print(f"Files:     {file_count:,}")
    print(f"Unpacked:  {unpacked_bytes:,} bytes ({unpacked_bytes / (1024 * 1024):.1f} MiB)")
    print(f"Zip size:  {zip_bytes:,} bytes ({zip_bytes / (1024 * 1024):.1f} MiB)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
