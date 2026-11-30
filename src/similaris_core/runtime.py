"""Finds local media tools and packaged resources."""

from __future__ import annotations

import os
import shutil
import subprocess
import sys
from pathlib import Path


def resource_roots() -> tuple[Path, ...]:
    package_parent = Path(__file__).resolve().parent.parent
    bundle = Path(getattr(sys, "_MEIPASS", package_parent))
    return tuple(dict.fromkeys((bundle, package_parent, Path(sys.executable).resolve().parent)))


def repository_root() -> Path | None:
    for parent in Path(__file__).resolve().parents:
        if (parent / "src" / "similaris_core" / "__main__.py").is_file():
            return parent
    return None


def find_resource(relative_path: str) -> Path:
    roots = resource_roots()
    if (repository := repository_root()) is not None:
        roots += (repository,)
    for root in roots:
        if (candidate := root / relative_path).is_file():
            return candidate
    raise FileNotFoundError(relative_path)


def subprocess_window_options() -> dict[str, int]:
    """Prevent bundled console tools from opening a terminal on Windows."""
    return {"creationflags": getattr(subprocess, "CREATE_NO_WINDOW", 0x08000000)} if sys.platform == "win32" else {}


def find_ffmpeg() -> str | None:
    encontrado = shutil.which("ffmpeg")
    if encontrado:
        return encontrado
    roots = resource_roots()
    if (repository := repository_root()) is not None:
        roots += (repository,)
    for root in roots:
        for name in ("ffmpeg", "ffmpeg.exe"):
            if (candidate := root / name).is_file():
                return str(candidate)
    try:
        import imageio_ffmpeg
        return imageio_ffmpeg.get_ffmpeg_exe()
    except Exception:
        return None


def find_enhancement_engine() -> str | None:
    executable_name = "realesrgan-ncnn-vulkan.exe" if os.name == "nt" else "realesrgan-ncnn-vulkan"
    found = shutil.which(executable_name)
    if found:
        return found
    roots = resource_roots()
    repository = repository_root()
    if repository is not None:
        roots += (repository,)
    for root in roots:
        if (candidate := root / executable_name).is_file():
            return str(candidate)

    tool_roots = roots[:1]
    if repository is not None:
        tool_roots += (
            repository / ".build-tools" / "realesrgan-full",
            repository / "dist" / "python-core" / "SimilarisCore",
        )
    for root in tool_roots:
        if root.is_dir():
            match = next(root.rglob(executable_name), None)
            if match and match.is_file():
                return str(match)
    return None
