"""Plans and applies duplicate separation."""

from __future__ import annotations

import os
import shutil
import uuid
from collections.abc import Sequence
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING

from .filesystem import available_path

if TYPE_CHECKING:
    from .comparison import PhotoInfo


@dataclass(frozen=True)
class PlannedPhoto:
    path: Path
    width: int
    height: int
    size: int
    modified_ns: int

    @property
    def area(self) -> int:
        return self.width * self.height


@dataclass(frozen=True)
class DuplicatePlan:
    folder: Path
    sensitivity: str
    fingerprint: tuple[tuple[str, int, int], ...]
    groups: tuple[tuple[PlannedPhoto, ...], ...]


@dataclass(frozen=True)
class SeparationRecord:
    moved: Path
    kept: Path
    moved_resolution: tuple[int, int]
    kept_resolution: tuple[int, int]


def separate(fotos: Sequence[PhotoInfo], grupos: list[list[int]], destino: Path) -> list[Path]:
    destino.mkdir(parents=True, exist_ok=True)
    movidas: list[Path] = []
    for grupo in grupos:
        # Preserva a maior resolução; tamanho em bytes desempata.
        ordem = sorted(grupo, key=lambda i: (fotos[i].area, fotos[i].tamanho), reverse=True)
        for indice in ordem[1:]:
            origem = fotos[indice].caminho
            alvo = available_path(destino / origem.name)
            shutil.move(origem, alvo)
            movidas.append(alvo)
    return movidas


def photo_fingerprint(paths: list[Path]) -> tuple[tuple[str, int, int], ...]:
    return tuple(
        (str(path.resolve()), metadata.st_size, metadata.st_mtime_ns)
        for path in paths for metadata in (path.stat(),)
    )


def build_duplicate_plan(
    folder: Path, sensitivity: str, photos: Sequence[PhotoInfo], groups: list[list[int]],
    paths: list[Path],
) -> DuplicatePlan:
    planned_groups = []
    for group in groups:
        ordered = sorted(group, key=lambda i: (photos[i].area, photos[i].tamanho), reverse=True)
        planned_groups.append(tuple(
            PlannedPhoto(
                photos[index].caminho, photos[index].largura, photos[index].altura,
                photos[index].tamanho, photos[index].caminho.stat().st_mtime_ns,
            )
            for index in ordered
        ))
    return DuplicatePlan(
        folder, sensitivity, photo_fingerprint(paths), tuple(planned_groups)
    )


def plan_is_current(
    plan: DuplicatePlan | None, folder: Path, sensitivity: str, paths: list[Path]
) -> bool:
    if plan is None or plan.folder != folder or plan.sensitivity != sensitivity:
        return False
    try:
        return plan.fingerprint == photo_fingerprint(paths)
    except OSError:
        return False


def apply_duplicate_plan(plan: DuplicatePlan, destination: Path) -> list[SeparationRecord]:
    destination.mkdir(parents=True, exist_ok=True)
    records: list[SeparationRecord] = []
    for group in plan.groups:
        kept = group[0]
        for duplicate in group[1:]:
            target = available_path(destination / duplicate.path.name)
            shutil.move(duplicate.path, target)
            records.append(SeparationRecord(
                target, kept.path, (duplicate.width, duplicate.height),
                (kept.width, kept.height),
            ))
    return records


def write_duplicate_report(
    destination: Path, records: list[SeparationRecord], language: str
) -> Path:
    labels = {
        "pt-BR": (
            "RELATÓRIO DE IMAGENS DUPLICADAS", "Imagem separada", "Imagem mantida",
            "Resoluções", "separada", "mantida", "Motivo",
            "A imagem mantida possui melhor resolução.",
        ),
        "en-US": (
            "DUPLICATE IMAGE REPORT", "Separated image", "Kept image",
            "Resolutions", "separated", "kept", "Reason",
            "The kept image has the better resolution.",
        ),
        "es-ES": (
            "INFORME DE IMÁGENES DUPLICADAS", "Imagen separada", "Imagen conservada",
            "Resoluciones", "separada", "conservada", "Motivo",
            "La imagen conservada tiene mejor resolución.",
        ),
    }
    title, moved_label, kept_label, sizes_label, moved_size_label, kept_size_label, reason_label, reason = labels[language]
    lines = [title, "=" * len(title), ""]
    for record in records:
        moved_size = f"{record.moved_resolution[0]}x{record.moved_resolution[1]}"
        kept_size = f"{record.kept_resolution[0]}x{record.kept_resolution[1]}"
        lines.extend((
            f"{moved_label}: {record.moved.name}",
            f"{kept_label}: {record.kept.name}",
            f"{sizes_label}: {moved_size_label} {moved_size} | {kept_size_label} {kept_size}",
            f"{reason_label}: {reason}", "", "-" * 60, "",
        ))
    report = destination / "report.txt"
    temporary = destination / f".report.{uuid.uuid4().hex}.tmp"
    temporary.write_text("\n".join(lines) + "\n", encoding="utf-8")
    os.replace(temporary, report)
    return report
