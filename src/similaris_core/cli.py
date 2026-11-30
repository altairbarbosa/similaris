"""Command-line interface for local media operations."""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

import cv2
from PIL import UnidentifiedImageError

from . import comparison
from .filesystem import IMAGE_EXTENSIONS, VIDEO_EXTENSIONS, photos_in_folder, rename_photos, sha256, valid_rename_prefix
from .localization import localized_print
from .media import compress_images, convert_image, convert_video, enhance_image
from .organization import DuplicatePlan, apply_duplicate_plan, build_duplicate_plan, plan_is_current, write_duplicate_report
from .runtime import find_resource


_LAST_DUPLICATE_PLAN: DuplicatePlan | None = None


def parse_arguments(argv: list[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Find visually duplicate photos and organize a folder."
    )
    parser.add_argument("folder", nargs="?", default=".", type=Path)
    parser.add_argument("--review-manifest", type=Path, help="write visual review candidates without moving files")
    parser.add_argument("--review-inventory", action="store_true", help="include all analyzed images in the review manifest")
    parser.add_argument("--similarity-model", type=Path, help="optional local DINOv2 ONNX model for AI comparison")
    parser.add_argument("--rename-file-list", type=Path, help="read the paths to rename from a JSON array")
    parser.add_argument("--compress-only", action="store_true", help="losslessly optimize JPEG and PNG copies")
    parser.add_argument("--files", nargs="+", type=Path, default=None)
    parser.add_argument("--output-folder", type=Path, default=None)
    parser.add_argument("--apply", "--aplicar", action="store_true", help="modify files")
    parser.add_argument("--skip-duplicates", "--nao-separar", action="store_true")
    parser.add_argument("--rename", "--renomear", action="store_true", dest="rename_photos")
    parser.add_argument("--rename-prefix", "--prefixo", default="img")
    parser.add_argument("--duplicates-folder", "--destino", default="duplicates")
    parser.add_argument(
        "--convert-images", "--converter-imagens", action="store_true", dest="convert_images"
    )
    parser.add_argument(
        "--convert-videos", "--converter-videos", action="store_true", dest="convert_videos"
    )
    parser.add_argument(
        "--convert-all", "--converter-tudo", action="store_true", dest="convert_all"
    )
    parser.add_argument(
        "--converted-folder", "--pasta-convertidos", default="converted"
    )
    parser.add_argument(
        "--convert-only", "--somente-converter", action="store_true", dest="convert_only",
    )
    parser.add_argument("--enhance-images", action="store_true", dest="enhance_images")
    parser.add_argument("--enhance-only", action="store_true", dest="enhance_only")
    parser.add_argument("--enhanced-folder", default="enhanced")
    parser.add_argument("--enhancement-scale", type=int, choices=(2, 3, 4), default=2)
    parser.add_argument(
        "--enhancement-model", choices=("photo", "illustration"), default="photo"
    )
    parser.add_argument("--enhancement-model-directory", type=Path)
    parser.add_argument(
        "--jpg-quality", "--qualidade-jpg", type=int, default=92, metavar="1-100",
    )
    parser.add_argument(
        "--image-format", choices=("jpg", "png", "webp"), default="jpg",
    )
    parser.add_argument(
        "--video-quality", "--qualidade-video", type=int, default=20, metavar="CRF",
    )
    parser.add_argument(
        "--video-format", choices=("mp4", "avi", "mkv"), default="mp4",
    )
    parser.add_argument("--language", choices=("pt-BR", "en-US", "es-ES"), default="en-US")
    parser.add_argument(
        "--sensitivity", choices=("conservative", "balanced", "sensitive", "ai"),
        default="balanced", help="duplicate detection sensitivity",
    )
    return parser.parse_args(argv)


def run_enhancement(
    args: argparse.Namespace, folder: Path, selected_files: list[Path] | None = None,
    output_folder: Path | None = None,
) -> tuple[int, list[str]]:
    if not args.enhance_images:
        return 0, []
    destination = output_folder or (folder / args.enhanced_folder)
    completed = 0
    failures: list[str] = []
    sources = selected_files if selected_files is not None else photos_in_folder(folder)
    sources = [source for source in sources if source.suffix.lower() in IMAGE_EXTENSIONS]
    model_options = {"model_directory": args.enhancement_model_directory} if args.enhancement_model_directory else {}
    total = len(sources)
    for index, source in enumerate(sources, 1):
        initial_percent = (completed * 100 / total) if total else 100
        localized_print(
            args.language,
            f"Progresso da melhoria: {completed}/{total} ({initial_percent:.1f}%) — processando {source.name}",
        )
        try:
            target = enhance_image(
                source, destination, args.enhancement_scale, args.enhancement_model,
                lambda phase: localized_print(args.language, f"    {source.name}: {phase}"),
                **model_options,
            )
            completed += 1
            localized_print(args.language, f"  imagem melhorada: {source.name} -> {target.name}")
        except Exception as error:
            failures.append(f"{source.name}: {error}")
            localized_print(args.language, f"    falha em {source.name}: {error}")
        finished_percent = (index * 100 / total) if total else 100
        localized_print(
            args.language,
            f"Progresso da melhoria: {index}/{total} ({finished_percent:.1f}%) — etapa concluída",
        )
    return completed, failures


def run_conversions(
    args: argparse.Namespace, pasta: Path, selected_files: list[Path] | None = None,
    output_folder: Path | None = None,
) -> tuple[int, int, list[str]]:
    imagens = args.convert_images or args.convert_all
    videos = args.convert_videos or args.convert_all
    if not imagens and not videos:
        return 0, 0, []

    destino = output_folder or (pasta / args.converted_folder)
    destino.mkdir(parents=True, exist_ok=True)
    feitas_imagens = feitas_videos = 0
    falhas: list[str] = []
    entradas = selected_files if selected_files is not None else [p for p in pasta.iterdir() if p.is_file()]
    entradas = sorted(entradas, key=lambda p: p.name.casefold())

    if imagens:
        for origem in (p for p in entradas if p.suffix.lower() in IMAGE_EXTENSIONS):
            try:
                alvo = convert_image(
                    origem, destino, args.jpg_quality, args.image_format,
                )
                feitas_imagens += 1
                localized_print(args.language, f"  imagem: {origem.name} -> {alvo.name}")
            except Exception as erro:
                failure = f"{origem.name}: {erro}"
                falhas.append(failure)
                localized_print(args.language, f"Falha na conversão de {failure}", file=sys.stderr)

    if videos:
        for origem in (p for p in entradas if p.suffix.lower() in VIDEO_EXTENSIONS):
            try:
                alvo = convert_video(
                    origem, destino, args.video_quality, args.video_format,
                )
                feitas_videos += 1
                localized_print(args.language, f"  vídeo: {origem.name} -> {alvo.name}")
            except Exception as erro:
                failure = f"{origem.name}: {erro}"
                falhas.append(failure)
                localized_print(args.language, f"Falha na conversão de {failure}", file=sys.stderr)
    return feitas_imagens, feitas_videos, falhas


def main(argv: list[str] | None = None) -> int:
    global _LAST_DUPLICATE_PLAN
    args = parse_arguments(argv)
    if args.rename_file_list:
        if args.files or not (args.skip_duplicates and args.apply and args.rename_photos):
            print("--rename-file-list requires rename-only mode.", file=sys.stderr)
            return 2
        args.files = [Path(path) for path in json.loads(args.rename_file_list.read_text(encoding="utf-8"))]
        if not args.files:
            return 0
    if args.review_inventory and not args.review_manifest:
        print("--review-inventory requires --review-manifest.", file=sys.stderr)
        return 2
    if args.sensitivity == "ai" and not args.review_manifest:
        print("AI comparison requires --review-manifest.", file=sys.stderr)
        return 2
    if args.review_manifest and any((args.apply, args.rename_photos, args.skip_duplicates,
                                     args.convert_all, args.convert_images, args.convert_videos, args.enhance_images)):
        raise ValueError("Review requires a read-only duplicate scan.")
    pasta = args.folder.expanduser().resolve()
    selected_files = (
        [path.expanduser().resolve() for path in args.files] if args.files else None
    )
    output_folder = args.output_folder.expanduser().resolve() if args.output_folder else None
    if not pasta.is_dir():
        localized_print(args.language, f"Pasta inexistente: {pasta}", file=sys.stderr)
        return 2
    if selected_files is not None:
        missing = [path for path in selected_files if not path.is_file()]
        if missing:
            localized_print(args.language, f"Arquivo inexistente: {missing[0]}", file=sys.stderr)
            return 2

    if args.compress_only:
        return compress_images(pasta, selected_files, output_folder or pasta / "compressed", args.language)

    if not 1 <= args.jpg_quality <= 100:
        localized_print(args.language, "--qualidade-jpg deve estar entre 1 e 100.", file=sys.stderr)
        return 2
    if not 0 <= args.video_quality <= 51:
        localized_print(args.language, "--qualidade-video deve estar entre 0 e 51.", file=sys.stderr)
        return 2
    args.rename_prefix = args.rename_prefix.strip()
    if (args.rename_photos or args.review_inventory) and not valid_rename_prefix(args.rename_prefix):
        localized_print(args.language, "--prefixo contém um nome ou caractere inválido.", file=sys.stderr)
        return 2

    quer_converter = args.convert_images or args.convert_videos or args.convert_all
    if args.convert_only and not quer_converter:
        localized_print(args.language, "--somente-converter exige uma opção --converter-*.", file=sys.stderr)
        return 2
    if args.enhance_only and not args.enhance_images:
        localized_print(args.language, "--enhance-only requires --enhance-images.", file=sys.stderr)
        return 2
    if quer_converter:
        conversion_destination = output_folder or (pasta / args.converted_folder)
        localized_print(args.language, f"Convertendo arquivos para {conversion_destination}...")
        n_imagens, n_videos, falhas_conversao = run_conversions(
            args, pasta, selected_files, conversion_destination
        )
        localized_print(args.language, f"Conversões concluídas: {n_imagens} imagem(ns), {n_videos} vídeo(s).")
        if falhas_conversao:
            localized_print(args.language, f"Falharam {len(falhas_conversao)} conversão(ões):")
            for falha in falhas_conversao:
                localized_print(args.language, f"  {falha}")

    if args.enhance_images:
        enhancement_destination = output_folder or (pasta / args.enhanced_folder)
        localized_print(args.language, f"Melhorando imagens para {enhancement_destination}...")
        enhanced_count, enhancement_failures = run_enhancement(
            args, pasta, selected_files, enhancement_destination
        )
        localized_print(args.language, f"Melhoria concluída: {enhanced_count} imagem(ns) melhorada(s).")
        if enhancement_failures:
            localized_print(args.language, f"Falharam {len(enhancement_failures)} imagem(ns):")
            for failure in enhancement_failures:
                localized_print(args.language, f"  {failure}")

    if args.convert_only or args.enhance_only:
        return 1 if (locals().get("falhas_conversao") or locals().get("enhancement_failures")) else 0

    caminhos = (
        [path for path in selected_files if path.suffix.lower() in IMAGE_EXTENSIONS]
        if selected_files is not None else photos_in_folder(pasta)
    )
    if not caminhos:
        if args.review_manifest:
            empty_review = {"Groups": [], "Photos": []} if args.review_inventory else []
            args.review_manifest.write_text(json.dumps(empty_review), encoding="utf-8")
        localized_print(args.language, "Nenhuma imagem compatível encontrada.")
        return 0

    if args.skip_duplicates:
        operacoes = []
        if args.rename_photos:
            operacoes.append("rename_photos as imagens")
        if not args.apply:
            if operacoes:
                localized_print(args.language, "Simulação: " + " e ".join(operacoes) + ".")
                localized_print(args.language, "Use --aplicar para realizar as alterações.")
            return 0
        restantes = caminhos
        if args.rename_photos:
            restantes = rename_photos(restantes, args.rename_prefix)
            localized_print(args.language, f"Renomeadas {len(restantes)} imagens.")
        return 0

    if args.apply and plan_is_current(_LAST_DUPLICATE_PLAN, pasta, args.sensitivity, caminhos):
        localized_print(
            args.language,
            "Reutilizando o resultado da última simulação; nenhuma nova comparação é necessária.",
        )
        destino = output_folder or (pasta / args.duplicates_folder)
        records = apply_duplicate_plan(_LAST_DUPLICATE_PLAN, destino)
        report = write_duplicate_report(destino, records, args.language)
        _LAST_DUPLICATE_PLAN = None
        restantes = [path for path in caminhos if path.exists()]
        if args.rename_photos:
            restantes = rename_photos(restantes, args.rename_prefix)
        localized_print(args.language, f"Concluído: {len(records)} repetida(s) movida(s) para {destino}.")
        localized_print(args.language, f"Relatório criado em {report}.")
        if args.rename_photos:
            localized_print(args.language, f"Renomeadas {len(restantes)} imagens.")
        return 0

    localized_print(args.language, f"Analisando {len(caminhos)} imagens em {pasta}...")
    reader = comparison.analyze
    if args.sensitivity == "ai":
        reader = (
            comparison.dinov2_photo_reader(args.similarity_model)
            if args.similarity_model
            else comparison.neural_photo_reader(find_resource("assets/squeezenet11.onnx"))
        )
    fotos = []
    falhas: list[tuple[Path, str]] = []
    for numero, caminho in enumerate(caminhos, 1):
        try:
            fotos.append(reader(caminho))
        except (OSError, ValueError, UnidentifiedImageError, cv2.error) as erro:
            falhas.append((caminho, str(erro)))
        if numero % 100 == 0:
            localized_print(args.language, f"  {numero}/{len(caminhos)} processadas")

    def comparison_progress(completed: int, total: int) -> None:
        percent = (completed * 100 / total) if total else 100
        localized_print(
            args.language,
            f"  Comparando imagens: {completed}/{total} pares verificados ({percent:.1f}%)",
        )

    if args.sensitivity == "ai":
        for path, error in falhas:
            print(f"{path.name}: {error}", file=sys.stderr)
        if not fotos:
            return 1
        grupos = comparison.neural_groups(fotos, advanced=args.similarity_model is not None)
    else:
        grupos = comparison.group_duplicates(fotos, args.sensitivity, comparison_progress)
    if args.review_manifest:
        photos = [{"Path": str(photo.caminho.resolve()), "Hash": photo.hash_arquivo,
                   "Width": photo.largura, "Height": photo.altura, "Bytes": photo.tamanho}
                  for photo in fotos]
        candidates = [[photos[i] for i in group] for group in grupos]
        review = {"Groups": candidates, "Photos": photos} if args.review_inventory else candidates
        args.review_manifest.write_text(json.dumps(review), encoding="utf-8")
        return 0

    _LAST_DUPLICATE_PLAN = build_duplicate_plan(
        pasta, args.sensitivity, fotos, grupos, caminhos
    )
    quantidade = sum(len(grupo) - 1 for grupo in grupos)
    localized_print(args.language, f"Encontrados {len(grupos)} grupos e {quantidade} arquivos repetidos.")
    for numero, grupo in enumerate(grupos, 1):
        ordem = sorted(grupo, key=lambda i: (fotos[i].area, fotos[i].tamanho), reverse=True)
        localized_print(args.language, f"  Grupo {numero}: manter {fotos[ordem[0]].caminho.name}")
        for indice in ordem[1:]:
            localized_print(args.language, f"    separar {fotos[indice].caminho.name}")

    if falhas:
        localized_print(args.language, f"Aviso: {len(falhas)} arquivo(s) não puderam ser lidos:")
        for caminho, erro in falhas:
            localized_print(args.language, f"  {caminho.name}: {erro}")

    if not args.apply:
        localized_print(args.language, "\nSimulação concluída. Use --aplicar para realizar as alterações.")
        return 0

    destino = output_folder or (pasta / args.duplicates_folder)
    records = apply_duplicate_plan(_LAST_DUPLICATE_PLAN, destino)
    report = write_duplicate_report(destino, records, args.language)
    _LAST_DUPLICATE_PLAN = None
    restantes = [path for path in caminhos if path.exists()]
    if args.rename_photos:
        restantes = rename_photos(restantes, args.rename_prefix)

    localized_print(args.language, f"\nConcluído: {len(records)} repetida(s) movida(s) para {destino}.")
    localized_print(args.language, f"Relatório criado em {report}.")
    if args.rename_photos:
        localized_print(args.language, f"Renomeadas {len(restantes)} imagens.")
    return 0
