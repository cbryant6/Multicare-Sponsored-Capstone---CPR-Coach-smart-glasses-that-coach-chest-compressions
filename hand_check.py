r"""Where are the hands? Check photos or videos of hands on the manikin.

    python hand_check.py correct.mp4                           # one clip
    python hand_check.py correct.mp4 head6.mp4 feet6.mp4       # compare clips with the first one
    python hand_check.py correct.mp4 --target-mm 0,120         # hand target, from the marker centre
    python hand_check.py --make-tag                            # hand_tag.pdf, the backup hand tag

Every picture needs the printed chest marker (chest_marker.pdf) in view. The
hand is found by the hand tag if one is visible, otherwise by a ready-made
hand-tracking model (MediaPipe Hands).

For each clip it saves <name>_checked.mp4 (or .jpg), so you can see what the
computer saw, and <name>_checked.csv with one row per frame.

Trust the COMPARISON with the correct clip more than the absolute numbers. A
hand sits a few centimetres above the chest, so seen at a slant it can look 2
to 3 cm away from where it is. That shift is about the same in every clip
filmed from the same place, so it cancels out in a comparison.
"""

from __future__ import annotations

import argparse
import csv
import os
import sys
from dataclasses import dataclass
from pathlib import Path

os.environ.setdefault("GLOG_minloglevel", "2")
os.environ.setdefault("TF_CPP_MIN_LOG_LEVEL", "3")

import cv2  # noqa: E402
import numpy as np  # noqa: E402

from cpr_engine.marker import (  # noqa: E402
    DICTIONARY,
    MarkerLayout,
    detect_marker,
    draw_overlay,
    hand_position_mm,
)

TAG_ID = 8                  # the chest marker is number 7
TAG_SIZE_MM = 40.0
PHOTO_TYPES = {".jpg", ".jpeg", ".png", ".bmp"}
VIDEO_TYPES = {".mp4", ".mov", ".m4v", ".avi"}
CROPS_MM = (360.0, 280.0, 460.0)    # squares of chest around the target that the hand model looks at
CROP_PX = 720
HEEL = 0.6                  # the point of the top hand that sits over the bottom hand's heel: this far from
                            # wrist to middle knuckle. Set on one correct clip (Coleman, Dec 18, 2026), then
                            # checked on two clips with the hands 6 cm off; not yet checked on other people.
MIN_SEEN = 0.5              # below this share of frames, a clip is not reliable


@dataclass
class Clip:
    name: str
    frames: int = 0
    marker: int = 0         # frames with the chest marker
    hand: int = 0           # frames with the marker and a hand
    how: str = "-"
    position: np.ndarray | None = None      # median hand position, marker millimetres
    spread: float = float("nan")            # half the frames are within this many mm of it


class HandFinder:
    """The heel of a hand, in image pixels, or None."""

    def __init__(self, layout: MarkerLayout, use_model: bool = True):
        self.layout = layout
        self.hands = None
        if use_model:
            try:
                import mediapipe as mp

                self.hands = mp.solutions.hands.Hands(
                    static_image_mode=True, max_num_hands=2, model_complexity=1,
                    min_detection_confidence=0.3,
                )
            except (ImportError, AttributeError):
                print("NOTE  The hand-tracking model is not installed, so only the hand tag will be found.")
                print("      To install it: pip install -r requirements-hands.txt (needs Python 3.12 or 3.11)")

    def find(self, image, sighting):
        tag = detect_marker(image, MarkerLayout(marker_size_mm=TAG_SIZE_MM), marker_id=TAG_ID)
        if tag is not None:
            return tag.corners_px.mean(axis=0), "tag"
        if self.hands is None:
            return None, "-"
        point = self._model(image, sighting)
        return point, "model" if point is not None else "-"

    def _model(self, image, sighting):
        # Look straight down at the patch of chest around the target: the hands
        # are then large and always the same way up, whoever is filming.
        for size in CROPS_MM:
            point = self._look(image, sighting, size)
            if point is not None:
                return point
        return None

    def _look(self, image, sighting, size_mm):
        tx, ty = self.layout.target_offset_mm
        half = size_mm / 2.0
        s = CROP_PX / size_mm
        mm_to_crop = np.array([[s, 0, (half - tx) * s], [0, s, (half - ty) * s], [0, 0, 1.0]])
        warp = mm_to_crop @ sighting.px_to_mm
        crop = cv2.warpPerspective(image, warp, (CROP_PX, CROP_PX))
        for turn in (0, 1, 3, 2):
            view = np.ascontiguousarray(np.rot90(crop, turn))
            found = self.hands.process(cv2.cvtColor(view, cv2.COLOR_BGR2RGB)).multi_hand_landmarks
            if not found:
                continue
            heels = []
            for hand in found:
                p = np.array([[q.x, q.y] for q in hand.landmark]) * CROP_PX
                heels.append(p[0] + HEEL * (p[9] - p[0]))
            x, y = np.mean(heels, axis=0)       # two hands stacked: the middle of both
            for _ in range(turn):               # undo the quarter turns
                x, y = CROP_PX - y, x
            back = np.linalg.inv(warp) @ np.array([x, y, 1.0])
            return back[:2] / back[2]
        return None


def frames_of(path: Path, every: int):
    if path.suffix.lower() in PHOTO_TYPES:
        image = cv2.imread(str(path))
        if image is not None:
            yield 0.0, image
        return
    video = cv2.VideoCapture(str(path))
    fps = video.get(cv2.CAP_PROP_FPS) or 30.0
    i = 0
    while True:
        ok, image = video.read()
        if not ok:
            break
        if i % every == 0:
            yield i / fps, image
        i += 1
    video.release()


def check(path: Path, layout: MarkerLayout, finder: HandFinder, every: int) -> Clip:
    clip = Clip(path.stem)
    is_photo = path.suffix.lower() in PHOTO_TYPES
    points, used, rows, writer = [], [], [], None
    for t, image in frames_of(path, every):
        clip.frames += 1
        sighting = detect_marker(image, layout)
        hand, how, where = None, "-", None
        if sighting is not None:
            clip.marker += 1
            hand, how = finder.find(image, sighting)
            if hand is not None:
                where = hand_position_mm(sighting, hand, layout)
                points.append(where)
                used.append(how)
        rows.append([f"{t:.2f}", int(sighting is not None), how,
                     *(("", "") if where is None else (f"{where[0]:.1f}", f"{where[1]:.1f}"))])

        seen = draw_overlay(image, sighting, layout, hand)
        if is_photo:
            cv2.imwrite(str(path.with_name(path.stem + "_checked.jpg")), seen)
            continue
        scale = min(1.0, 960 / max(seen.shape[:2]))
        seen = cv2.resize(seen, None, fx=scale, fy=scale)
        if writer is None:
            out = path.with_name(path.stem + "_checked.mp4")
            writer = cv2.VideoWriter(str(out), cv2.VideoWriter_fourcc(*"mp4v"), 10,
                                     (seen.shape[1], seen.shape[0]))
        writer.write(seen)
    if writer is not None:
        writer.release()

    clip.hand = len(points)
    if points:
        p = np.array(points)
        clip.position = np.median(p, axis=0)
        clip.spread = float(np.median(np.hypot(*(p - clip.position).T)))
        clip.how = max(set(used), key=used.count)
    with open(path.with_name(path.stem + "_checked.csv"), "w", newline="") as f:
        w = csv.writer(f)
        w.writerow(["t_s", "marker_found", "hand_from", "right_mm", "toward_feet_mm"])
        w.writerows(rows)
    return clip


def words(move_mm) -> str:
    """A shift in marker millimetres, in plain words."""
    x, y = (v / 10.0 for v in move_mm)
    parts = []
    if abs(y) >= 0.5:
        parts.append(f"{abs(y):.1f} cm toward the {'feet' if y > 0 else 'head'}")
    if abs(x) >= 0.5:
        parts.append(f"{abs(x):.1f} cm to the {'right' if x > 0 else 'left'}")
    return " and ".join(parts) if parts else "no real difference (under 0.5 cm)"


def make_tag(path: str = "hand_tag.pdf") -> None:
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    w, h, half = 215.9, 279.4, TAG_SIZE_MM / 2.0
    fig = plt.figure(figsize=(w / 25.4, h / 25.4))
    ax = fig.add_axes([0, 0, 1, 1])
    ax.set_xlim(0, w)
    ax.set_ylim(0, h)
    ax.axis("off")
    image = cv2.aruco.generateImageMarker(cv2.aruco.getPredefinedDictionary(DICTIONARY), TAG_ID, 600)
    for cx in (w / 2 - 40, w / 2 + 40):         # two copies, one spare
        for cy in (185.0,):
            ax.imshow(image, cmap="gray", vmin=0, vmax=255, interpolation="nearest",
                      extent=(cx - half, cx + half, cy - half, cy + half))
            o = half + 8.0
            ax.plot([cx - o, cx + o, cx + o, cx - o, cx - o], [cy - o, cy - o, cy + o, cy + o, cy - o],
                    color="0.6", lw=0.6, ls=(0, (4, 3)))
    ax.text(w / 2, h - 30, "CPR coach hand tag", ha="center", fontsize=16)
    ax.text(w / 2, h - 38, f"ArUco 4x4_50, number {TAG_ID}, {TAG_SIZE_MM:.0f} mm square (second copy is a spare)",
            ha="center", fontsize=9, color="0.3")
    ry = 110.0
    ax.plot([w / 2 - 50, w / 2 + 50], [ry, ry], color="black", lw=1)
    for i in range(11):
        ax.plot([w / 2 - 50 + 10 * i] * 2, [ry - 2.5, ry + 2.5], color="black", lw=1)
    ax.text(w / 2, ry - 8, "This line must measure 100 mm. Print at 100% scale (\"fit to page\" off).",
            ha="center", fontsize=8)
    for i, line in enumerate([
        "1. Cut along the dashed line. Keep the white margin: the computer needs it.",
        "2. Glue it to stiff card so it stays flat.",
        "3. Tape it to the back of the TOP hand (or a glove), in the same place every time.",
    ]):
        ax.text(45, 80 - 7 * i, line, fontsize=9, color="0.2")
    fig.savefig(path)
    plt.close(fig)
    print(f"saved {path}. Print at 100% scale.")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("files", nargs="*", help="photos or videos; the first is the correct position")
    parser.add_argument("--target-mm", default="0,120",
                        help="hand target from the marker centre: right,toward-feet in mm")
    parser.add_argument("--every", type=int, default=3, help="check one frame in this many")
    parser.add_argument("--tag-only", action="store_true", help="use only the hand tag, not the hand model")
    parser.add_argument("--make-tag", action="store_true", help="save the printable hand tag and stop")
    args = parser.parse_args()
    if args.make_tag:
        make_tag()
        return 0
    if not args.files:
        parser.print_help()
        return 1
    tx, ty = (float(v) for v in args.target_mm.split(","))
    layout = MarkerLayout(target_offset_mm=(tx, ty))
    finder = HandFinder(layout, use_model=not args.tag_only)

    clips = []
    for name in args.files:
        path = Path(name)
        if not path.exists() or path.suffix.lower() not in PHOTO_TYPES | VIDEO_TYPES:
            print(f"SKIPPED  {name}: " + ("not a photo or video" if path.exists() else "no such file"))
            continue
        print(f"checking {path.name} ...", flush=True)
        clip = check(path, layout, finder, max(1, args.every))
        if clip.frames == 0:
            print(f"SKIPPED  {name}: could not be opened")
            continue
        clips.append(clip)
    if not clips:
        return 1

    print()
    print(f"{'clip':<24}{'frames':>7}{'marker seen':>13}{'hand seen':>11}{'found by':>10}{'steadiness':>12}")
    for c in clips:
        spread = f"{c.spread / 10:.1f} cm" if c.hand else "-"
        print(f"{c.name[:23]:<24}{c.frames:>7}{c.marker / c.frames:>13.0%}{c.hand / c.frames:>11.0%}"
              f"{c.how:>10}{spread:>12}")
    print()
    first = clips[0]
    for c in clips:
        if c.hand == 0:
            print(f"{c.name}: no hand found" + (" (the chest marker was not found either)." if not c.marker else "."))
            continue
        if c is first:
            print(f"{c.name}: looks {words(c.position - np.array([tx, ty]))} from the target."
                  .replace("looks no real difference (under 0.5 cm) from", "looks right on"))
        elif first.hand:
            print(f"{c.name}: compared with {first.name}, the hand moved {words(c.position - first.position)}."
                  .replace("the hand moved no real", "there is no real"))
        else:
            print(f"{c.name}: nothing to compare with, because no hand was found in {first.name}.")
        if c.hand / c.frames < MIN_SEEN:
            print(f"    NOT RELIABLE: the hand was seen in only {c.hand / c.frames:.0%} of frames.")
    if len({c.how for c in clips if c.hand}) > 1:
        print("\nNOTE  Some clips used the hand tag and others the hand model. Compare like with like.")
    print("\nOpen the _checked files to see what the computer saw.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
