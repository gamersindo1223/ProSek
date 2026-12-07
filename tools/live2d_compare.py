#!/usr/bin/env python3
"""Compare a Unity Live2D render against the software reference.

Both images show the same model but come from different rasterizers with
different framing, so the comparison is on silhouettes: crop each to its
non-background pixels, scale to a common size, and report intersection over
union plus the mean colour distance inside the overlap.

    live2d_compare.py cache/meta/live2d_ref.png preview/live2d_....png
"""

from __future__ import annotations

import sys
from pathlib import Path

import numpy as np
from PIL import Image

BACKGROUND = (20, 23, 31)


def silhouette(path: Path) -> tuple[np.ndarray, np.ndarray]:
    image = np.asarray(Image.open(path).convert("RGB"), dtype=np.float32)
    mask = np.any(np.abs(image - np.array(BACKGROUND, dtype=np.float32)) > 6, axis=2)
    ys, xs = np.nonzero(mask)
    if len(xs) == 0:
        raise SystemExit(f"{path}: nothing but background")
    crop = image[ys.min():ys.max() + 1, xs.min():xs.max() + 1]
    crop_mask = mask[ys.min():ys.max() + 1, xs.min():xs.max() + 1]
    return crop, crop_mask


def resample(image: np.ndarray, mask: np.ndarray, size: tuple[int, int]):
    """Nearest-neighbour resize that keeps the mask aligned with the colour."""
    height, width = size
    ys = (np.arange(height) * image.shape[0] // height).clip(0, image.shape[0] - 1)
    xs = (np.arange(width) * image.shape[1] // width).clip(0, image.shape[1] - 1)
    return image[ys][:, xs], mask[ys][:, xs]


def main(argv=None) -> int:
    argv = sys.argv[1:] if argv is None else argv
    if len(argv) != 2:
        raise SystemExit(__doc__)
    a_path, b_path = Path(argv[0]), Path(argv[1])
    a, a_mask = silhouette(a_path)
    b, b_mask = silhouette(b_path)

    # Scale to the reference's aspect box so the two silhouettes overlay.
    height = 480
    width = max(1, int(height * a.shape[1] / a.shape[0]))
    a, a_mask = resample(a, a_mask, (height, width))
    b, b_mask = resample(b, b_mask, (height, width))

    union = np.logical_or(a_mask, b_mask).sum()
    overlap = np.logical_and(a_mask, b_mask)
    print(f"reference {a_path}  coverage {a_mask.mean():.3f}")
    print(f"render    {b_path}  coverage {b_mask.mean():.3f}")
    print(f"silhouette IoU {overlap.sum() / union:.3f}  "
          f"(missing {np.logical_and(a_mask, ~b_mask).sum()} px, "
          f"extra {np.logical_and(b_mask, ~a_mask).sum()} px)")
    if overlap.any():
        delta = np.abs(a[overlap] - b[overlap]).mean(axis=0)
        print(f"mean |RGB| difference inside overlap: {delta.round(1)}  (overall {delta.mean():.1f}/255)")

    out = a_path.with_name(a_path.stem + "_vs_" + b_path.stem + ".png")
    overlay = np.zeros((height, width, 3), dtype=np.uint8)
    overlay[a_mask & b_mask] = (90, 200, 90)
    overlay[a_mask & ~b_mask] = (230, 60, 60)
    overlay[~a_mask & b_mask] = (60, 120, 230)
    Image.fromarray(overlay).save(out)
    print(f"overlay (green match, red missing, blue extra) -> {out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
