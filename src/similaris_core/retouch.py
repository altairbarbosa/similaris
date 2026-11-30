"""Restore small masked regions from matching texture in the same image."""

from pathlib import Path

import cv2
import numpy as np
from PIL import Image

from .local_ai import open_cpu_session


def _bounds(x, y, width, height, padding, shape):
    return (
        max(0, x - padding), max(0, y - padding),
        min(shape[1], x + width + padding), min(shape[0], y + height + padding),
    )


def _match_patch(search, excluded, template, context, origin, distance_weight):
    height, width = context.shape
    count = cv2.countNonZero(context)
    if not count or search.shape[0] < height or search.shape[1] < width:
        return None

    # Match the known surroundings and keep marked pixels out of every donor.
    errors = cv2.matchTemplate(search, template, cv2.TM_SQDIFF, mask=context)
    errors = np.maximum(errors, 0) / (3 * count)
    blocked = cv2.matchTemplate(excluded, np.ones((height, width), np.uint8), cv2.TM_CCORR) > 0.5
    errors[blocked | ~np.isfinite(errors)] = np.inf
    yy, xx = np.ogrid[:errors.shape[0], :errors.shape[1]]
    score = errors + distance_weight * ((xx - origin[0]) ** 2 + (yy - origin[1]) ** 2)
    y, x = np.unravel_index(score.argmin(), score.shape)
    return (int(x), int(y)) if errors[y, x] <= 32 ** 2 else None


def _nearby_texture(rgb, excluded, bounds):
    left, top, right, bottom = bounds
    width, height = right - left, bottom - top
    if max(width, height) > 640:
        return None

    template = rgb[top:bottom, left:right]
    context = (excluded[top:bottom, left:right] == 0).astype(np.uint8)
    sx, sy, ex, ey = _bounds(left, top, width, height, 2 * max(width, height), excluded.shape)
    search, holes = rgb[sy:ey, sx:ex], excluded[sy:ey, sx:ex]
    scale = min(1, 320 / max(search.shape[:2]))
    if scale < 1:
        # Search a preview first, then align the winning patch at full resolution.
        search_size = (max(1, round(search.shape[1] * scale)), max(1, round(search.shape[0] * scale)))
        patch_size = (max(1, round(width * scale)), max(1, round(height * scale)))
        match = _match_patch(
            cv2.resize(search, search_size, interpolation=cv2.INTER_AREA),
            (cv2.resize(holes * 255, search_size, interpolation=cv2.INTER_AREA) > 0).astype(np.uint8),
            cv2.resize(template, patch_size, interpolation=cv2.INTER_AREA),
            (cv2.resize(context * 255, patch_size, interpolation=cv2.INTER_AREA) == 255).astype(np.uint8),
            ((left - sx) * scale, (top - sy) * scale), 0.0003 / scale ** 2,
        )
        if match is None:
            return None
        x, y = sx + round(match[0] / scale), sy + round(match[1] / scale)
        sx, sy, ex, ey = _bounds(x, y, width, height, max(3, round(2 / scale)), excluded.shape)
        search, holes = rgb[sy:ey, sx:ex], excluded[sy:ey, sx:ex]

    match = _match_patch(search, holes, template, context, (left - sx, top - sy), 0.0003)
    if match is None:
        return None
    x, y = match
    donor = search[y:y + height, x:x + width].astype(np.float32)
    known = context.astype(bool)
    shift = np.clip((template[known] - donor[known]).mean(axis=0), -18, 18)
    return np.clip(donor + shift, 0, 255).astype(np.uint8)


def remove_objects(image: Image.Image, mask: Image.Image) -> Image.Image:
    """Fill selected pixels without resampling or changing the rest of the image."""
    pixels = np.asarray(image)
    rgb = np.ascontiguousarray(pixels[:, :, :3])
    excluded = (np.asarray(mask) != 0).astype(np.uint8)
    total, regions, boxes, _ = cv2.connectedComponentsWithStats(excluded, connectivity=8)
    output = pixels.copy()

    for index in range(1, total):
        x, y, width, height, _ = boxes[index]
        bounds = _bounds(x, y, width, height, max(8, min(24, max(width, height) // 5)), excluded.shape)
        left, top, right, bottom = bounds
        region = np.s_[top:bottom, left:right]
        selected = (regions[region] == index).astype(np.uint8)
        if not np.any(excluded[region] == 0):
            continue
        base = cv2.inpaint(rgb[region], excluded[region], 3, cv2.INPAINT_TELEA)
        texture = _nearby_texture(rgb, excluded, bounds)
        if texture is not None:
            opacity = np.minimum(cv2.distanceTransform(selected, cv2.DIST_L2, 3) / 2.0, 1)[..., None]
            base = np.rint(base * (1 - opacity) + texture * opacity).astype(np.uint8)
        affected = selected.astype(bool)
        result = output[region]
        result[affected, :3] = base[affected]
        alpha = np.ascontiguousarray(pixels[region][:, :, 3])
        if alpha.min() != alpha.max():
            restored_alpha = cv2.inpaint(alpha, excluded[region], 3, cv2.INPAINT_TELEA)
            result[affected, 3] = restored_alpha[affected]

    return Image.fromarray(output)


def remove_objects_with_ai(image: Image.Image, mask: Image.Image, model_path: Path) -> Image.Image:
    selection = mask.getbbox()
    if selection is None:
        return image.copy()

    left, top, right, bottom = selection
    context = max(32, max(right - left, bottom - top) // 2)
    bounds = _bounds(left, top, right - left, bottom - top, context, (image.height, image.width))
    original = image.crop(bounds)
    selection = mask.crop(bounds)
    width, height = original.size
    scale = 512 / max(width, height)
    resized_width, resized_height = max(1, round(width * scale)), max(1, round(height * scale))
    size = resized_width, resized_height
    rgb = np.asarray(original.convert("RGB").resize(size, Image.Resampling.LANCZOS), dtype=np.float32) / 255
    selected = np.asarray(selection.resize(size, Image.Resampling.BOX)) > 0

    x, y = (512 - resized_width) // 2, (512 - resized_height) // 2
    padding = ((y, 512 - resized_height - y), (x, 512 - resized_width - x))
    rgb = np.pad(rgb, (*padding, (0, 0)), mode="edge")
    selected = np.pad(selected.astype(np.float32), padding)

    session = open_cpu_session(model_path)
    restored = session.run(["output"], {
        "image": np.ascontiguousarray(rgb.transpose(2, 0, 1)[None]),
        "mask": selected[None, None],
    })[0][0].transpose(1, 2, 0)
    if not np.isfinite(restored).all():
        raise ValueError("The retouch model returned invalid pixels.")
    restored = np.rint(restored[y:y + resized_height, x:x + resized_width]).clip(0, 255).astype(np.uint8)
    fill = Image.fromarray(restored).resize(original.size, Image.Resampling.LANCZOS)
    fill.putalpha(original.getchannel("A"))
    patch = Image.composite(fill, original, selection)
    if max(original.size) <= 1600:
        patch = _blend_ai_boundary(original, patch, selection)

    output = image.copy()
    output.paste(patch, bounds[:2])
    return output


def _blend_ai_boundary(original: Image.Image, generated: Image.Image, selection: Image.Image) -> Image.Image:
    quick = remove_objects(original, selection)
    mask = np.asarray(selection) > 0
    quick_error = _boundary_error(quick, mask)
    if _boundary_error(generated, mask) > max(quick_error + 10, quick_error * 1.65):
        return quick

    # Feather into nearby texture without exposing the original object through the mask.
    distance = cv2.distanceTransform(mask.astype(np.uint8), cv2.DIST_L2, 3)
    opacity = Image.fromarray(np.rint(np.minimum(distance / 3, 1) * 255).astype(np.uint8))
    return Image.composite(generated, quick, opacity)


def _boundary_error(image: Image.Image, mask: np.ndarray) -> float:
    pixels = np.asarray(image, dtype=np.int16)[..., :3]
    horizontal = np.abs(pixels[:, 1:] - pixels[:, :-1])[mask[:, 1:] != mask[:, :-1]]
    vertical = np.abs(pixels[1:] - pixels[:-1])[mask[1:] != mask[:-1]]
    return float(horizontal.sum() + vertical.sum()) / max(horizontal.size + vertical.size, 1)
