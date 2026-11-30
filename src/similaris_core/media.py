"""Converts, enhances, and compresses media files."""

from __future__ import annotations

import os
import subprocess
import sys
import tempfile
import uuid
from pathlib import Path
from typing import Callable

from PIL import Image, ImageOps

from .filesystem import IMAGE_EXTENSIONS, available_path, converted_name
from .runtime import find_enhancement_engine, find_ffmpeg, subprocess_window_options


def convert_image(
    origem: Path, destino: Path, qualidade: int, formato: str = "jpg",
) -> Path:
    formatos = {
        "jpg": (".jpg", "JPEG"),
        "png": (".png", "PNG"),
        "webp": (".webp", "WEBP"),
    }
    if formato not in formatos:
        raise ValueError(f"formato de imagem não suportado: {formato}")
    extensao, formato_pillow = formatos[formato]
    alvo = converted_name(origem, destino, extensao)
    temporario = alvo.with_name(f".{alvo.name}.{uuid.uuid4().hex}.tmp")
    try:
        with Image.open(origem) as imagem:
            imagem = ImageOps.exif_transpose(imagem)
            possui_transparencia = imagem.mode in {"RGBA", "LA"} or (
                imagem.mode == "P" and "transparency" in imagem.info
            )
            if formato == "jpg" and possui_transparencia:
                rgba = imagem.convert("RGBA")
                fundo = Image.new("RGB", rgba.size, "white")
                fundo.paste(rgba, mask=rgba.getchannel("A"))
                imagem = fundo
            elif formato == "jpg":
                imagem = imagem.convert("RGB")
            elif possui_transparencia:
                imagem = imagem.convert("RGBA")
            else:
                imagem = imagem.convert("RGB")
            # Não redimensiona: preserva toda a resolução da imagem de origem.
            opcoes: dict[str, object] = {"format": formato_pillow}
            if formato == "jpg":
                opcoes.update(
                    quality=qualidade, optimize=True, progressive=True, subsampling=0,
                )
            elif formato == "png":
                opcoes.update(optimize=True, compress_level=6)
            else:
                opcoes.update(quality=qualidade, method=6)
            imagem.save(temporario, **opcoes)
        os.replace(temporario, alvo)
        return alvo
    finally:
        if temporario.exists():
            temporario.unlink()


def convert_video(
    origem: Path, destino: Path, crf: int, formato: str = "mp4",
) -> Path:
    ffmpeg = find_ffmpeg()
    if not ffmpeg:
        raise RuntimeError(
            "ffmpeg não encontrado. Verifique se o ffmpeg está instalado ou incluído no Similaris."
        )
    if formato not in {"mp4", "avi", "mkv"}:
        raise ValueError(f"formato de vídeo não suportado: {formato}")
    alvo = converted_name(origem, destino, f".{formato}")
    temporario = alvo.with_name(f".{alvo.stem}.{uuid.uuid4().hex}.{formato}")
    h264_crf = max(18, min(35, crf))
    codecs = (
        ["-c:v", "mpeg4", "-q:v", str(max(1, min(31, round(crf / 4)))),
         "-c:a", "libmp3lame", "-b:a", "192k"]
        if formato == "avi"
        else ["-c:v", "libx264", "-preset", "medium", "-crf", str(h264_crf),
              "-profile:v", "high", "-tag:v", "avc1", "-c:a", "aac", "-b:a", "192k"]
    )
    comando = [
        ffmpeg, "-hide_banner", "-loglevel", "error", "-y", "-i", str(origem),
        "-map", "0:V:0", "-map", "0:a?", "-map_metadata", "0",
        # H.264 exige dimensões pares; reduz no máximo um pixel quando necessário.
        "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2:out_range=tv,format=yuv420p",
        *codecs,
    ]
    if formato == "mp4":
        comando.extend(("-movflags", "+faststart"))
    comando.append(str(temporario))
    try:
        subprocess.run(
            comando, check=True, capture_output=True, text=True,
            **subprocess_window_options(),
        )
        os.replace(temporario, alvo)
        return alvo
    except subprocess.CalledProcessError as erro:
        details = (erro.stderr or erro.stdout or "").strip()
        if details:
            raise RuntimeError(f"ffmpeg falhou com código {erro.returncode}: {details}") from erro
        raise RuntimeError(f"ffmpeg falhou com código {erro.returncode}") from erro
    finally:
        if temporario.exists():
            temporario.unlink()


def enhance_image(
    source: Path, destination: Path, scale: int, model: str,
    progress: Callable[[str], None] | None = None,
    *,
    model_directory: Path | None = None,
) -> Path:
    """Upscale one image locally with the bundled Real-ESRGAN NCNN/Vulkan engine."""
    engine = find_enhancement_engine()
    if not engine:
        raise RuntimeError("Real-ESRGAN enhancement engine was not found")

    destination.mkdir(parents=True, exist_ok=True)
    target = available_path(destination / f"{source.stem}-{scale}x.png")
    model_name = "realesrgan-x4plus" if model == "photo" else "realesrgan-x4plus-anime"
    model_directory = model_directory or Path(engine).resolve().parent / "models"
    if not model_directory.is_dir():
        raise RuntimeError("Real-ESRGAN model files were not found")
    engine_scale = 4
    with tempfile.TemporaryDirectory(prefix="similaris-enhance-") as temporary_folder:
        normalized = Path(temporary_folder) / "input.png"
        temporary_output = Path(temporary_folder) / "output.png"
        if progress:
            progress("preparando a imagem")
        with Image.open(source) as image:
            input_image = ImageOps.exif_transpose(image)
            input_alpha = (
                input_image.getchannel("A").copy()
                if input_image.mode in {"LA", "RGBA"} and input_image.getchannel("A").getextrema()[0] < 255
                else None
            )
            input_image.convert("RGB").save(normalized, format="PNG")
        command = [
            engine, "-i", str(normalized), "-o", str(temporary_output),
            "-s", str(engine_scale), "-n", model_name, "-m", str(model_directory), "-f", "png",
        ]
        try:
            if progress:
                progress("Real-ESRGAN em execução")
            subprocess.run(
                command, check=True, capture_output=True, text=True,
                **subprocess_window_options(),
            )
        except subprocess.CalledProcessError as error:
            details = (error.stderr or error.stdout or "").strip()
            raise RuntimeError(
                "Real-ESRGAN failed. Verify that a Vulkan-compatible GPU and driver are available"
                + (f": {details}" if details else "")
            ) from error
        if not temporary_output.is_file():
            raise RuntimeError("Real-ESRGAN completed without creating an output image")
        if progress:
            progress("validando o resultado")
        with Image.open(normalized) as input_image, Image.open(temporary_output) as output_image:
            engine_size = (input_image.width * engine_scale, input_image.height * engine_scale)
            if output_image.size != engine_size:
                raise RuntimeError(
                    f"Real-ESRGAN returned {output_image.size}; expected {engine_size}"
                )
            expected_size = (input_image.width * scale, input_image.height * scale)
            if output_image.size != expected_size:
                output_image = output_image.resize(expected_size, Image.Resampling.LANCZOS)
            if input_alpha is not None:
                alpha = input_alpha.resize(output_image.size, Image.Resampling.LANCZOS)
                result = output_image.convert("RGBA")
                result.putalpha(alpha)
            else:
                result = output_image.convert("RGB")
            result.save(temporary_output, format="PNG")
        os.replace(temporary_output, target)
        if progress:
            progress("arquivo salvo")
    return target


def compress_images(folder: Path, files: list[Path] | None, destination: Path, language: str) -> int:
    import oxipng
    import turbojpeg

    summary = {
        "pt-BR": "{} cópia(s) menor(es) · {} KiB economizados · {} sem redução · {} falha(s)",
        "es-ES": "{} copia(s) más pequeña(s) · {} KiB ahorrados · {} sin reducción · {} fallo(s)",
        "en-US": "{} smaller copy/copies · {} KiB saved · {} without reduction · {} failure(s)",
    }
    candidates = files if files is not None else sorted(folder.iterdir())
    sources = [p for p in dict.fromkeys(candidates) if p.is_file() and p.suffix.lower() in {".jpg", ".jpeg", ".png"}]
    if not sources:
        print({"pt-BR": "Nenhuma imagem JPEG ou PNG encontrada.",
               "es-ES": "No se encontraron imágenes JPEG o PNG."}.get(language, "No JPEG or PNG images found."))
        return 0

    saved = written = failures = 0
    for index, source in enumerate(sources, 1):
        try:
            data = source.read_bytes()
            if source.suffix.lower() == ".png":
                optimized = oxipng.optimize_from_memory(data, level=2, optimize_alpha=False)
            else:
                # Multi-picture JPEGs and motion photos may have data after the primary image.
                with Image.open(source) as image:
                    ordinary_jpeg = image.format == "JPEG" and getattr(image, "n_frames", 1) == 1
                optimized = turbojpeg.transform(data, optimize=True) if ordinary_jpeg and data.endswith(b"\xff\xd9") else data
            if len(optimized) < len(data):
                destination.mkdir(parents=True, exist_ok=True)
                with tempfile.NamedTemporaryFile(dir=destination, suffix=".tmp", delete=False) as output:
                    temporary = Path(output.name)
                try:
                    temporary.write_bytes(optimized)
                    while True:
                        target = available_path(destination / source.name)
                        try:
                            if os.name == "nt":
                                temporary.rename(target)
                            else:
                                os.link(temporary, target)
                            break
                        except FileExistsError:
                            continue
                finally:
                    temporary.unlink(missing_ok=True)
                saved += len(data) - len(optimized)
                written += 1
        except Exception as error:
            print(f"{source.name}: {error}", file=sys.stderr, flush=True)
            failures += 1
        print(f"{index}/{len(sources)} ({index * 100 / len(sources):.0f}%)  {source.name}", flush=True)
    print(summary.get(language, summary["en-US"]).format(written, f"{saved / 1024:.2f}",
                                                        len(sources) - written - failures, failures), flush=True)
    return int(failures > 0)
