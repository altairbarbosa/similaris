import unittest

import numpy as np
from PIL import Image

from src.similaris_core.retouch import _blend_ai_boundary, remove_objects


class RetouchTests(unittest.TestCase):
    def test_ai_fallback_uses_nearby_color_when_a_fill_leaves_a_hard_seam(self):
        original = np.full((60, 60, 4), (90, 140, 180, 255), dtype=np.uint8)
        selection = np.zeros((60, 60), dtype=np.uint8)
        selection[20:40, 20:40] = 255
        covered = original.copy()
        covered[selection > 0, :3] = (240, 240, 0)
        hallucinated = original.copy()
        hallucinated[selection > 0, :3] = (0, 0, 0)

        repair = _blend_ai_boundary(
            Image.fromarray(covered), Image.fromarray(hallucinated), Image.fromarray(selection),
        )

        result = np.asarray(repair)
        np.testing.assert_array_equal(result[selection == 0], original[selection == 0])
        self.assertLess(np.abs(result.astype(float) - original).mean(), 2)

    def test_small_removal_preserves_a_textured_horizon(self):
        y, x = np.mgrid[:360, :720]
        horizon = y - 175
        waves = 14 * np.sin(0.29 * x + 0.73 * horizon) + 10 * np.sin(0.45 * x - 0.67 * horizon)
        sky = np.stack((30 + 0.10 * y, 118 + 0.12 * y, 190 + 0.09 * y), axis=-1)
        sea = np.stack((30 + waves, 76 + waves, 130 + waves), axis=-1)
        colors = np.where((horizon >= 0)[..., None], sea, sky).astype(np.uint8)
        original = np.dstack((colors, np.full(x.shape, 255, dtype=np.uint8)))
        selected = (x - 365) ** 2 + horizon ** 2 <= 26 ** 2
        covered = original.copy()
        covered[selected, :3] = (240, 130, 30)
        mask = Image.fromarray(selected.astype(np.uint8) * 255)

        result = np.asarray(remove_objects(Image.fromarray(covered), mask))

        np.testing.assert_array_equal(result[~selected], original[~selected])
        difference = np.abs(result[selected, :3].astype(float) - original[selected, :3])
        self.assertLess(difference.mean(), 5)
