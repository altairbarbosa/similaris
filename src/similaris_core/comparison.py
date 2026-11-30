"""Image analysis and duplicate matching."""

from __future__ import annotations

from dataclasses import dataclass
from functools import lru_cache
from pathlib import Path
from typing import Callable

import cv2
import imagehash
import numpy as np
from PIL import Image, ImageFilter, ImageOps

from .filesystem import sha256
from .local_ai import open_cpu_session


@dataclass(frozen=True)
class PhotoInfo:
    caminho: Path
    largura: int
    altura: int
    tamanho: int
    hash_arquivo: str
    @property
    def area(self) -> int:
        return self.largura * self.altura


@dataclass(frozen=True)
class Photo(PhotoInfo):
    phash: object
    dhash: object
    ahash: object
    cinza: object
    bordas: object
    grayscale: object
    color_histogram: object
    keypoints: object
    descriptors: object


@dataclass(frozen=True)
class NeuralPhoto(PhotoInfo):
    embedding: np.ndarray


def neural_photo_reader(model_path: Path) -> Callable[[Path], NeuralPhoto]:
    net = cv2.dnn.readNetFromONNX(str(model_path))
    net.setPreferableBackend(cv2.dnn.DNN_BACKEND_OPENCV)
    features = next(name for name in net.getLayerNames() if name.endswith("squeezenet0_concat7"))
    def embed(pixels: np.ndarray) -> np.ndarray:
        net.setInput(cv2.dnn.blobFromImage(pixels))
        return net.forward(features).mean(axis=(2, 3)).ravel()

    return _embedding_reader(embed, lambda image: image.resize((224, 224), Image.Resampling.BILINEAR))


def dinov2_photo_reader(model_path: Path) -> Callable[[Path], NeuralPhoto]:
    session = open_cpu_session(model_path)

    def embed(pixels: np.ndarray) -> np.ndarray:
        inputs = np.ascontiguousarray(pixels.transpose(2, 0, 1)[None])
        tokens = session.run(["last_hidden_state"], {"pixel_values": inputs})[0]
        return tokens[0, 0].copy()

    return _embedding_reader(embed, lambda image: ImageOps.fit(image, (224, 224), Image.Resampling.BICUBIC, bleed=1 / 16))


def _embedding_reader(
    embed: Callable[[np.ndarray], np.ndarray],
    prepare: Callable[[Image.Image], Image.Image],
) -> Callable[[Path], NeuralPhoto]:
    mean = np.array([0.485, 0.456, 0.406], dtype=np.float32)
    std = np.array([0.229, 0.224, 0.225], dtype=np.float32)

    def read(path: Path) -> NeuralPhoto:
        with Image.open(path) as source:
            width, height = source.size
            if source.getexif().get(274, 1) in {5, 6, 7, 8}:
                width, height = height, width
            source.draft("RGB", (224, 224))
            thumbnail = prepare(ImageOps.exif_transpose(source).convert("RGB"))
            pixels = (np.asarray(thumbnail, dtype=np.float32) / 255 - mean) / std
        vector = embed(pixels)
        vector /= max(float(np.linalg.norm(vector)), 1e-12)
        return NeuralPhoto(path, width, height, path.stat().st_size, sha256(path), vector)

    return read


def neural_groups(photos: list[NeuralPhoto], *, advanced: bool = False) -> list[list[int]]:
    if not photos:
        return []
    vectors = np.stack([photo.embedding for photo in photos])
    remaining = np.array(sorted(range(len(photos)), key=lambda i: (photos[i].area, photos[i].tamanho),
                                reverse=True))
    groups = []
    analyze_candidate = lru_cache(maxsize=32)(analyze)
    while remaining.size > 1:
        anchor, rest = remaining[0], remaining[1:]
        similarity = np.einsum("ij,j->i", vectors[rest], vectors[anchor])
        matches = similarity >= (0.96 if advanced else 0.94)
        if advanced:
            for candidate in np.flatnonzero((similarity >= 0.82) & ~matches):
                try:
                    first = analyze_candidate(photos[anchor].caminho)
                    second = analyze_candidate(photos[rest[candidate]].caminho)
                    matches[candidate] = compare_photos(first, second, "sensitive").duplicate
                except (OSError, ValueError, cv2.error):
                    # An unavailable candidate can be excluded without losing other groups.
                    continue
        if matches.any():
            groups.append([int(anchor), *rest[matches].tolist()])
        remaining = rest[~matches]
    return groups


def analyze(caminho: Path) -> Photo:
    with Image.open(caminho) as origem:
        largura, altura = origem.size
        orientacao = origem.getexif().get(274, 1)
        if orientacao in {5, 6, 7, 8}:
            largura, altura = altura, largura

        # JPEGs grandes podem ser decodificados diretamente em resolução reduzida.
        origem.draft("RGB", (512, 512))
        imagem = ImageOps.exif_transpose(origem)
        imagem.thumbnail((512, 512))
        imagem = imagem.convert("RGB")
        rgb_array = np.asarray(imagem, dtype=np.uint8)
        grayscale = cv2.cvtColor(rgb_array, cv2.COLOR_RGB2GRAY)
        keypoints: tuple[object, ...] = ()
        descriptors = None
        # ORB builds an internal image pyramid. OpenCV 5 raises an assertion
        # while resizing that pyramid when either source dimension is one
        # pixel, so keep the other perceptual signatures and omit only the
        # geometric descriptors for these unusual images.
        if min(grayscale.shape[:2]) >= 2:
            orb = cv2.ORB_create(
                nfeatures=1200, scaleFactor=1.2, nlevels=8, fastThreshold=12
            )
            try:
                detected_keypoints, descriptors = orb.detectAndCompute(grayscale, None)
                keypoints = tuple(detected_keypoints)
            except cv2.error:
                descriptors = None
        hsv = cv2.cvtColor(rgb_array, cv2.COLOR_RGB2HSV)
        color_histogram = cv2.calcHist([hsv], [0, 1], None, [24, 16], [0, 180, 0, 256])
        cv2.normalize(color_histogram, color_histogram)
        cinza_imagem = ImageOps.autocontrast(ImageOps.grayscale(imagem)).resize(
            (64, 64), Image.Resampling.LANCZOS
        )
        bordas_imagem = cinza_imagem.filter(ImageFilter.FIND_EDGES)

        def assinatura(imagem_assinatura: Image.Image) -> object:
            valores = np.asarray(imagem_assinatura, dtype=np.float32).reshape(-1)
            valores = (valores - valores.mean()) / (valores.std() + 1e-6)
            return valores.astype(np.float16)

        return Photo(
            caminho=caminho,
            largura=largura,
            altura=altura,
            tamanho=caminho.stat().st_size,
            hash_arquivo=sha256(caminho),
            phash=imagehash.phash(imagem, hash_size=16),
            dhash=imagehash.dhash(imagem, hash_size=16),
            ahash=imagehash.average_hash(imagem, hash_size=8),
            cinza=assinatura(cinza_imagem),
            bordas=assinatura(bordas_imagem),
            grayscale=grayscale,
            color_histogram=color_histogram.flatten().astype(np.float32),
            keypoints=keypoints,
            descriptors=descriptors,
        )


@dataclass(frozen=True)
class MatchEvidence:
    duplicate: bool
    confidence: float
    method: str
    inliers: int = 0
    overlap: float = 0.0
    changed_fraction: float = 0.0


SENSITIVITY = {
    "conservative": {"hash": 0.94, "geometry": 0.88, "inlier_ratio": 0.48, "inliers": 16, "changed": 0.035},
    "balanced": {"hash": 0.90, "geometry": 0.80, "inlier_ratio": 0.36, "inliers": 11, "changed": 0.055},
    "sensitive": {"hash": 0.86, "geometry": 0.72, "inlier_ratio": 0.27, "inliers": 8, "changed": 0.10},
}


def _normalized_correlation(first: np.ndarray, second: np.ndarray) -> float:
    first_values = first.astype(np.float32).reshape(-1)
    second_values = second.astype(np.float32).reshape(-1)
    first_values -= first_values.mean()
    second_values -= second_values.mean()
    denominator = float(np.linalg.norm(first_values) * np.linalg.norm(second_values))
    return float(np.dot(first_values, second_values) / denominator) if denominator else 0.0


def _structural_similarity(first: np.ndarray, second: np.ndarray, mask: np.ndarray) -> float:
    valid = mask > 0
    if int(valid.sum()) < 256:
        return 0.0
    x = first[valid].astype(np.float64)
    y = second[valid].astype(np.float64)
    mean_x, mean_y = x.mean(), y.mean()
    variance_x, variance_y = x.var(), y.var()
    covariance = ((x - mean_x) * (y - mean_y)).mean()
    c1, c2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    return float(
        ((2 * mean_x * mean_y + c1) * (2 * covariance + c2))
        / ((mean_x**2 + mean_y**2 + c1) * (variance_x + variance_y + c2))
    )


def _global_evidence(a: Photo, b: Photo, sensitivity: str) -> MatchEvidence:
    proporcao_a = a.largura / a.altura
    proporcao_b = b.largura / b.altura
    aspect_delta = abs(proporcao_a - proporcao_b) / max(proporcao_a, proporcao_b)

    pd = a.phash - b.phash
    dd = a.dhash - b.dhash
    ad = a.ahash - b.ahash
    correlacao_cinza = float(
        np.dot(a.cinza.astype(np.float32), b.cinza.astype(np.float32)) / 4096
    )
    correlacao_bordas = float(
        np.dot(a.bordas.astype(np.float32), b.bordas.astype(np.float32)) / 4096
    )
    histogram = float(cv2.compareHist(a.color_histogram, b.color_histogram, cv2.HISTCMP_CORREL))
    hash_score = max(0.0, 1.0 - (pd / 256.0))
    global_score = (
        0.34 * hash_score + 0.26 * max(0.0, correlacao_cinza)
        + 0.25 * max(0.0, correlacao_bordas) + 0.15 * max(0.0, histogram)
    )

    # O primeiro limite encontra recompressões quase idênticas. O segundo é
    # tolerante a cor, brilho, contraste e filtros, mas exige bordas coincidentes
    # para não confundir fotografias consecutivas com poses diferentes.
    almost_identical = (
        aspect_delta <= 0.015 and pd <= 10 and dd <= 20 and ad <= 8
        and correlacao_cinza >= 0.94
    )
    threshold = SENSITIVITY[sensitivity]["hash"]
    duplicate = almost_identical or (aspect_delta <= 0.03 and global_score >= threshold)
    return MatchEvidence(duplicate, min(1.0, global_score), "global")


def _is_geometric_candidate(a: Photo, b: Photo) -> bool:
    """Cheap, permissive gate that keeps expensive feature matching off clear negatives."""
    hash_similarity = 1.0 - ((a.phash - b.phash) / 256.0)
    histogram_similarity = float(
        cv2.compareHist(a.color_histogram, b.color_histogram, cv2.HISTCMP_CORREL)
    )
    aspect_a = a.largura / a.altura
    aspect_b = b.largura / b.altura
    same_orientation = abs(aspect_a - aspect_b) / max(aspect_a, aspect_b) <= 0.35
    rotated_orientation = abs(aspect_a - (1.0 / aspect_b)) / max(aspect_a, 1.0 / aspect_b) <= 0.35

    gray_a = a.cinza.astype(np.float32).reshape(64, 64)
    gray_b = b.cinza.astype(np.float32).reshape(64, 64)
    edge_a = a.bordas.astype(np.float32).reshape(64, 64)
    edge_b = b.bordas.astype(np.float32).reshape(64, 64)
    gray_correlation = max(
        float(np.dot(gray_a.reshape(-1), np.rot90(gray_b, turns).reshape(-1)) / 4096)
        for turns in range(4)
    )
    edge_correlation = max(
        float(np.dot(edge_a.reshape(-1), np.rot90(edge_b, turns).reshape(-1)) / 4096)
        for turns in range(4)
    )

    # Rotation-aware low-resolution structure keeps transformed copies while
    # preventing visually related photo sessions from reaching ORB matching.
    return (
        hash_similarity >= 0.62
        or gray_correlation >= 0.55
        or edge_correlation >= 0.43
        or histogram_similarity >= 0.94
        or (
            (same_orientation or rotated_orientation)
            and histogram_similarity >= 0.90
            and (gray_correlation >= 0.40 or edge_correlation >= 0.38)
        )
    )


def _symmetric_ratio_matches(a: Photo, b: Photo) -> list[object]:
    """Return Lowe-ratio matches that also agree in the reverse direction."""
    matcher = cv2.BFMatcher(cv2.NORM_HAMMING)
    forward_pairs = matcher.knnMatch(a.descriptors, b.descriptors, k=2)
    reverse_pairs = matcher.knnMatch(b.descriptors, a.descriptors, k=2)
    forward = {
        match.queryIdx: match
        for pair in forward_pairs if len(pair) == 2
        for match in pair[:1] if match.distance < 0.78 * pair[1].distance
    }
    reverse = {
        match.queryIdx: match
        for pair in reverse_pairs if len(pair) == 2
        for match in pair[:1] if match.distance < 0.78 * pair[1].distance
    }
    return [
        match for query_index, match in forward.items()
        if match.trainIdx in reverse and reverse[match.trainIdx].trainIdx == query_index
    ]


def _geometric_evidence(a: Photo, b: Photo, sensitivity: str) -> MatchEvidence:
    if a.descriptors is None or b.descriptors is None:
        return MatchEvidence(False, 0.0, "geometry")
    if len(a.keypoints) < 8 or len(b.keypoints) < 8:
        return MatchEvidence(False, 0.0, "geometry")

    good = _symmetric_ratio_matches(a, b)
    if len(good) < 8:
        return MatchEvidence(False, 0.0, "geometry")

    source_points = np.float32([b.keypoints[match.trainIdx].pt for match in good]).reshape(-1, 1, 2)
    target_points = np.float32([a.keypoints[match.queryIdx].pt for match in good]).reshape(-1, 1, 2)
    robust_method = getattr(cv2, "USAC_MAGSAC", cv2.RANSAC)
    homography, inlier_mask = cv2.findHomography(source_points, target_points, robust_method, 3.5)
    if homography is None or inlier_mask is None:
        return MatchEvidence(False, 0.0, "geometry")

    inliers = int(inlier_mask.sum())
    inlier_ratio = inliers / len(good)
    height, width = a.grayscale.shape

    # Reject degenerate or implausible projections before the expensive warp.
    source_height, source_width = b.grayscale.shape
    corners = np.float32(
        [[0, 0], [source_width - 1, 0], [source_width - 1, source_height - 1], [0, source_height - 1]]
    ).reshape(-1, 1, 2)
    projected = cv2.perspectiveTransform(corners, homography).reshape(-1, 2)
    projected_area = abs(float(cv2.contourArea(projected.astype(np.float32))))
    area_ratio = projected_area / float(width * height)
    if not cv2.isContourConvex(projected.astype(np.float32)) or not 0.12 <= area_ratio <= 8.0:
        return MatchEvidence(False, 0.0, "geometry", inliers)

    aligned = cv2.warpPerspective(b.grayscale, homography, (width, height))
    source_mask = np.full(b.grayscale.shape, 255, dtype=np.uint8)
    overlap_mask = cv2.warpPerspective(source_mask, homography, (width, height))
    overlap = float(np.count_nonzero(overlap_mask)) / float(width * height)
    if overlap < 0.28:
        return MatchEvidence(False, 0.0, "geometry", inliers, overlap)

    structural = _structural_similarity(a.grayscale, aligned, overlap_mask)
    valid = overlap_mask > 0
    correlation = _normalized_correlation(a.grayscale[valid], aligned[valid])
    first_values = a.grayscale[valid].astype(np.float32)
    second_values = aligned[valid].astype(np.float32)
    first_values = (first_values - first_values.mean()) / (first_values.std() + 1e-6)
    second_values = (second_values - second_values.mean()) / (second_values.std() + 1e-6)
    changed_fraction = float(np.mean(np.abs(first_values - second_values) > 0.5))
    geometry_score = (
        0.38 * min(1.0, inlier_ratio / 0.65)
        + 0.25 * max(0.0, structural)
        + 0.25 * max(0.0, correlation)
        + 0.12 * min(1.0, overlap / 0.75)
    ) * max(0.0, 1.0 - changed_fraction)
    limits = SENSITIVITY[sensitivity]
    duplicate = (
        inliers >= limits["inliers"] and inlier_ratio >= limits["inlier_ratio"]
        and geometry_score >= limits["geometry"] and changed_fraction <= limits["changed"]
    )
    return MatchEvidence(
        duplicate, min(1.0, geometry_score), "geometry", inliers, overlap, changed_fraction
    )


def compare_photos(a: Photo, b: Photo, sensitivity: str = "balanced") -> MatchEvidence:
    if a.hash_arquivo == b.hash_arquivo:
        return MatchEvidence(True, 1.0, "sha256")
    global_result = _global_evidence(a, b, sensitivity)
    if global_result.duplicate:
        return global_result
    if not _is_geometric_candidate(a, b):
        return global_result
    geometric_result = _geometric_evidence(a, b, sensitivity)
    # A valid geometric confirmation must never be discarded merely because two
    # unrelated confidence scales happen to have different numeric values.
    if geometric_result.duplicate:
        return geometric_result
    return geometric_result if geometric_result.confidence >= global_result.confidence else global_result


def are_similar(a: Photo, b: Photo, sensitivity: str = "balanced") -> bool:
    return compare_photos(a, b, sensitivity).duplicate


def group_duplicates(
    fotos: list[Photo], sensitivity: str = "balanced",
    progress: Callable[[int, int], None] | None = None,
) -> list[list[int]]:
    # The highest-quality image is the anchor. Candidates must match the anchor,
    # which prevents A~B~C transitive chains from merging unrelated endpoints.
    ordered = sorted(range(len(fotos)), key=lambda i: (fotos[i].area, fotos[i].tamanho), reverse=True)
    groups: list[list[int]] = []
    comparisons = 0
    maximum_comparisons = len(fotos) * (len(fotos) - 1) // 2
    for index in ordered:
        for group in groups:
            comparisons += 1
            if are_similar(fotos[group[0]], fotos[index], sensitivity):
                group.append(index)
                break
            if progress and comparisons % 2500 == 0:
                progress(comparisons, maximum_comparisons)
        else:
            groups.append([index])
    if progress:
        progress(comparisons, maximum_comparisons)
    return [group for group in groups if len(group) > 1]
