"""File naming, discovery, and identity for media operations."""

from __future__ import annotations

import hashlib
import os
import uuid
from pathlib import Path


IMAGE_EXTENSIONS = {".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff"}


VIDEO_EXTENSIONS = {
    ".mp4", ".mov", ".avi", ".mkv", ".webm", ".m4v", ".wmv", ".flv", ".mts", ".m2ts"
}


def sha256(caminho: Path) -> str:
    resultado = hashlib.sha256()
    with caminho.open("rb") as arquivo:
        for bloco in iter(lambda: arquivo.read(1024 * 1024), b""):
            resultado.update(bloco)
    return resultado.hexdigest()


def available_path(destino: Path) -> Path:
    if not destino.exists():
        return destino
    contador = 2
    while True:
        candidato = destino.with_name(f"{destino.stem} ({contador}){destino.suffix}")
        if not candidato.exists():
            return candidato
        contador += 1


def photos_in_folder(pasta: Path) -> list[Path]:
    return sorted(
        (p for p in pasta.iterdir() if p.is_file() and p.suffix.lower() in IMAGE_EXTENSIONS),
        key=lambda p: p.name.casefold(),
    )


def valid_rename_prefix(prefixo: str) -> bool:
    """Return whether a prefix can safely form Windows file names."""
    prefixo = prefixo.strip()
    reservados = {
        "CON", "PRN", "AUX", "NUL",
        *(f"COM{numero}" for numero in range(1, 10)),
        *(f"LPT{numero}" for numero in range(1, 10)),
    }
    return bool(
        prefixo
        and prefixo not in {".", ".."}
        and prefixo[-1] not in {" ", "."}
        and not any(ord(caractere) < 32 or caractere in '<>:"/\\|?*' for caractere in prefixo)
        and prefixo.upper() not in reservados
    )


def rename_photos(fotos: list[Path], prefixo: str = "img") -> list[Path]:
    token = uuid.uuid4().hex
    staged: list[tuple[Path, Path]] = []
    renamed: dict[Path, Path] = {}
    try:
        for index, source in enumerate(dict.fromkeys(fotos), 1):
            temporary = source.with_name(f".organizar-{token}-{index}.tmp")
            _rename_without_replacing(source, temporary)
            staged.append((source, temporary))

        next_number = 1
        for source, temporary in staged:
            while True:
                destination = source.with_name(f"{prefixo} ({next_number}){source.suffix.lower()}")
                next_number += 1
                try:
                    _rename_without_replacing(temporary, destination)
                except FileExistsError:
                    continue
                renamed[temporary] = destination
                break
    except OSError as error:
        recovery_errors = []
        # Vacate completed destinations before restoring any of the original names.
        for temporary, destination in renamed.items():
            try:
                _rename_without_replacing(destination, temporary)
            except OSError as recovery_error:
                recovery_errors.append(str(recovery_error))
        for source, temporary in reversed(staged):
            if temporary.exists():
                try:
                    _rename_without_replacing(temporary, source)
                except OSError as recovery_error:
                    recovery_errors.append(str(recovery_error))
        if recovery_errors:
            raise OSError("File rename rollback could not finish: " + "; ".join(recovery_errors)) from error
        raise
    return list(renamed.values())


def _rename_without_replacing(source: Path, destination: Path) -> None:
    if os.name == "nt":
        source.rename(destination)
        return
    os.link(source, destination)
    try:
        source.unlink()
    except OSError:
        destination.unlink()
        raise


def converted_name(origem: Path, destino: Path, extensao: str) -> Path:
    return available_path(destino / f"{origem.stem}{extensao}")
