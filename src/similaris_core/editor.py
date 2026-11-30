"""Local image editing for the Similaris desktop app."""

import json
import subprocess
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageEnhance, ImageOps

from .retouch import remove_objects, remove_objects_with_ai
from .runtime import subprocess_window_options


def selection_box(image, selection):
    left, top, right, bottom = selection
    width, height = image.size
    left = min(width - 1, max(0, round(left * width)))
    top = min(height - 1, max(0, round(top * height)))
    return (
        left,
        top,
        min(width, max(left + 1, round(right * width))),
        min(height, max(top + 1, round(bottom * height))),
    )


def adjust_colors(image, request):
    alpha = image.getchannel("A")
    rgb = image.convert("RGB")
    for enhancer, key in (
        (ImageEnhance.Brightness, "brightness"),
        (ImageEnhance.Contrast, "contrast"),
        (ImageEnhance.Color, "saturation"),
        (ImageEnhance.Sharpness, "sharpness"),
    ):
        rgb = enhancer(rgb).enhance(1 + request[key] / 100)
    temperature = request["temperature"] / 500
    if temperature:
        red, green, blue = rgb.split()
        red = red.point(lambda value: round(value * (1 + temperature)))
        blue = blue.point(lambda value: round(value * (1 - temperature)))
        rgb = Image.merge("RGB", (red, green, blue))
    rgb.putalpha(alpha)
    return rgb


def brush_mask(size, strokes):
    width, height = size
    mask = Image.new("L", size)
    draw = ImageDraw.Draw(mask)
    for stroke in strokes:
        radius = max(1, round(stroke["radius"] * min(size)))
        points = [(round(x * (width - 1)), round(y * (height - 1))) for x, y in stroke["points"]]
        if len(points) > 1:
            draw.line(points, fill=255, width=radius * 2, joint="curve")
        for x, y in points:
            draw.ellipse((x - radius, y - radius, x + radius, y + radius), fill=255)
    if mask.getbbox() is None or mask.getextrema()[0] == 255:
        raise ValueError("Select a region with some surrounding image left unmarked.")
    return mask


def expand_canvas(image, request):
    width, height = image.size
    fraction = request["expansion"] / 100
    direction = request["direction"]
    horizontal, vertical = max(1, round(width * fraction)), max(1, round(height * fraction))
    left = horizontal if direction in ("all", "left") else 0
    right = horizontal if direction in ("all", "right") else 0
    top = vertical if direction in ("all", "top") else 0
    bottom = vertical if direction in ("all", "bottom") else 0
    expanded = Image.fromarray(np.pad(np.asarray(image), ((top, bottom), (left, right), (0, 0)), mode="reflect"))
    mask = Image.new("L", expanded.size, 255)
    mask.paste(0, (left, top, left + width, top + height))
    return expanded, mask


def generate_fill(image, mask, request, work_dir):
    # Bound inference resolution on CPU and composite only the selected pixels at full size.
    width, height = image.size
    ratio = 512 / max(width, height)
    size = (max(64, round(width * ratio / 64) * 64), max(64, round(height * ratio / 64) * 64))
    init_path, mask_path, result_path = (work_dir / name for name in ("init.png", "mask.png", "generated.png"))
    prompt_path = work_dir / "prompt.txt"
    prompt = request["prompt"].strip() or "continuous natural background matching the surrounding image"
    prompt_path.write_text(prompt, encoding="utf-8")
    image.convert("RGB").resize(size, Image.Resampling.LANCZOS).save(init_path)
    mask.resize(size, Image.Resampling.BOX).point(lambda value: 255 if value else 0).save(mask_path)
    engine = Path(request["engine"])
    subprocess.run(
        [
            str(engine), "--backend", "cpu", "--model", request["model"],
            "--init-img", str(init_path), "--mask", str(mask_path), "--output", str(result_path),
            "--width", str(size[0]), "--height", str(size[1]), "--steps", str(request["steps"]),
            "--strength", "1", "--cfg-scale", str(request["guidance"]), "--seed", str(request["seed"]),
            "--prompt-file", str(prompt_path),
        ],
        cwd=engine.parent,
        stdin=subprocess.DEVNULL,
        **subprocess_window_options(),
        check=True,
    )
    with Image.open(result_path) as result:
        generated = result.convert("RGBA").resize(image.size, Image.Resampling.LANCZOS)
    return Image.composite(generated, image, mask)


def run_edit(request_path):
    request = json.loads(request_path.read_text(encoding="utf-8"))
    with Image.open(request["source"]) as source:
        profile = source.info.get("icc_profile") if source.mode in {"RGB", "RGBA", "P"} else None
        image = ImageOps.exif_transpose(source).convert("RGBA")

    operation = request["operation"]
    if operation == "adjust":
        image = adjust_colors(image, request)
    elif operation == "rotate":
        image = image.transpose(Image.Transpose.ROTATE_270)
    elif operation == "crop":
        image = image.crop(selection_box(image, request["selection"]))
    elif operation in ("remove", "remove_ai", "generate"):
        mask = brush_mask(image.size, request["strokes"])
        if operation == "generate":
            image = generate_fill(image, mask, request, request_path.parent)
        elif operation == "remove_ai":
            image = remove_objects_with_ai(image, mask, Path(request["retouch_model"]))
        else:
            image = remove_objects(image, mask)
    elif operation in ("expand", "outpaint"):
        image, mask = expand_canvas(image, request)
        if operation == "outpaint":
            image = generate_fill(image, mask, request, request_path.parent)
    elif operation != "open":
        raise ValueError(f"Unknown image editing operation: {operation}")

    image.save(request["output"], format="PNG", icc_profile=profile)
