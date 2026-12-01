#!/usr/bin/env python3
"""Ultra-low-latency laptop camera MediaPipe Hand Landmarker UDP tracker."""

from __future__ import annotations

import argparse
from dataclasses import dataclass
import math
import os
from pathlib import Path
import socket
import struct
import sys
import time
import urllib.request
from typing import Any, Sequence

import cv2
import mediapipe as mp
import numpy as np

MAGIC = b"HM02"
DEFAULT_HOST = "127.0.0.1"
DEFAULT_PORT = 8766

GESTURE_NONE = 0
GESTURE_OPEN = 1
GESTURE_POINT = 2
GESTURE_PINCH = 3
GESTURE_FIST = 4
GESTURE_NAMES = ("NONE", "OPEN", "POINT", "PINCH", "FIST")

DEBOUNCE_FRAMES = 3
HAND_LOST_GRACE_MS = 150.0
PINCH_ENTER_3D = 0.22
PINCH_EXIT_3D = 0.34
PALM_3D_MIN = 0.03

MODEL_URL = (
    "https://storage.googleapis.com/mediapipe-models/"
    "hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task"
)

HAND_CONNECTIONS = (
    (0, 1), (1, 2), (2, 3), (3, 4),
    (0, 5), (5, 6), (6, 7), (7, 8),
    (5, 9), (9, 10), (10, 11), (11, 12),
    (9, 13), (13, 14), (14, 15), (15, 16),
    (13, 17), (17, 18), (18, 19), (19, 20),
    (0, 17),
)

# BGR colors for OpenCV preview matching hand_tracker.html
GESTURE_BGR_COLORS = {
    GESTURE_NONE: (184, 163, 148),
    GESTURE_OPEN: (248, 189, 56),
    GESTURE_POINT: (21, 204, 250),
    GESTURE_PINCH: (71, 224, 253),
    GESTURE_FIST: (249, 121, 232),
}

# Little-endian binary UDP protocol (no alignment padding)
# Header: 4s magic (b"HM02"), I sequence, f fps, B handCount -> 13 bytes
HEADER_STRUCT = struct.Struct("<4sIfB")
# Hand: B handedness (0=Left, 1=Right), B gestureId (0..4), f pinchStrength,
#       63f landmarks (21*3), 63f worldLandmarks (21*3) -> 510 bytes
HAND_STRUCT = struct.Struct("<BBf63f63f")

WINDOW_NAME = "HandMagic UDP Tracker"


@dataclass
class HandGestureState:
    """Independent per-hand pinch hysteresis and gesture debounce state."""

    was_pinching: bool = False
    confirmed_gesture: int = GESTURE_NONE
    candidate_gesture: int = GESTURE_NONE
    candidate_count: int = 0
    last_seen_ms: float = 0.0

    def reset(self) -> None:
        self.was_pinching = False
        self.confirmed_gesture = GESTURE_NONE
        self.candidate_gesture = GESTURE_NONE
        self.candidate_count = 0
        self.last_seen_ms = 0.0


@dataclass
class DetectedHand:
    """Raw MediaPipe detection result normalized for downstream classification."""

    handedness_id: int
    landmarks: Sequence[Any]
    world_landmarks: Sequence[Any] | None


@dataclass
class ProcessedHand:
    """Classified hand payload ready for binary UDP packing and preview rendering."""

    handedness_id: int
    gesture_id: int
    pinch_strength: float
    landmarks: Sequence[Any]
    world_landmarks: Sequence[Any] | None
    pinch_ratio_3d: float = 0.0


def _dist2d(a: Any, b: Any, aspect: float) -> float:
    return math.hypot((a.x - b.x) * aspect, a.y - b.y)


def _dist3d(a: Any, b: Any) -> float:
    return math.sqrt((a.x - b.x) ** 2 + (a.y - b.y) ** 2 + (a.z - b.z) ** 2)


def _debounce_gesture(state: HandGestureState, raw_gesture: int) -> int:
    if raw_gesture == GESTURE_PINCH:
        state.confirmed_gesture = GESTURE_PINCH
        state.candidate_gesture = GESTURE_PINCH
        state.candidate_count = 0
        return state.confirmed_gesture

    if state.confirmed_gesture == GESTURE_PINCH:
        # Release pinch immediately once pinchRatio3D passes exit hysteresis (0.34).
        state.confirmed_gesture = raw_gesture
        state.candidate_gesture = raw_gesture
        state.candidate_count = 0
        return state.confirmed_gesture

    if state.confirmed_gesture == GESTURE_NONE:
        state.confirmed_gesture = raw_gesture
        state.candidate_gesture = raw_gesture
        state.candidate_count = 0
        return state.confirmed_gesture

    if raw_gesture == state.confirmed_gesture:
        state.candidate_gesture = raw_gesture
        state.candidate_count = 0
        return state.confirmed_gesture

    if raw_gesture == state.candidate_gesture:
        state.candidate_count += 1
    else:
        state.candidate_gesture = raw_gesture
        state.candidate_count = 1

    if state.candidate_count >= DEBOUNCE_FRAMES:
        state.confirmed_gesture = raw_gesture
        state.candidate_count = 0

    return state.confirmed_gesture


def classify_hand_gesture(
    lm: Sequence[Any],
    wlm: Sequence[Any] | None,
    aspect: float,
    state: HandGestureState,
    now_ms: float,
) -> tuple[int, float, float]:
    """Classify gesture using 3D world-landmark pinch contact + OK-sign filtering."""

    def is_extended(tip: int, pip: int) -> bool:
        return _dist2d(lm[tip], lm[0], aspect) > _dist2d(lm[pip], lm[0], aspect) * 1.15

    idx_ext = is_extended(8, 6)
    mid_ext = is_extended(12, 10)
    ring_ext = is_extended(16, 14)
    pinky_ext = is_extended(20, 18)

    if wlm is not None and len(wlm) >= 21:
        palm_size_3d = max(_dist3d(wlm[0], wlm[9]), PALM_3D_MIN)
        pinch_ratio_3d = _dist3d(wlm[4], wlm[8]) / palm_size_3d
    else:
        palm_size_2d = max(_dist2d(lm[0], lm[9], aspect), 0.05)
        pinch_ratio_3d = _dist2d(lm[4], lm[8], aspect) / palm_size_2d

    # OK-sign rule: at least 2 of middle, ring, pinky must be extended to allow PINCH.
    ok_fingers_open = int(mid_ext) + int(ring_ext) + int(pinky_ext)
    ok_sign_valid = ok_fingers_open >= 2

    # Per-hand 3D hysteresis avoids accidental pinch triggers or threshold flicker.
    if state.was_pinching:
        state.was_pinching = (pinch_ratio_3d < PINCH_EXIT_3D) and ok_sign_valid
    else:
        state.was_pinching = (pinch_ratio_3d <= PINCH_ENTER_3D) and ok_sign_valid

    pinch_strength = max(0.0, min(1.0, (0.38 - pinch_ratio_3d) / (0.38 - 0.12)))

    if state.was_pinching:
        raw_gesture = GESTURE_PINCH
    elif not idx_ext and not mid_ext and not ring_ext and not pinky_ext:
        raw_gesture = GESTURE_FIST
    elif idx_ext and not mid_ext and not ring_ext:
        raw_gesture = GESTURE_POINT
    else:
        raw_gesture = GESTURE_OPEN

    state.last_seen_ms = now_ms
    gesture_id = _debounce_gesture(state, raw_gesture)
    return gesture_id, pinch_strength, pinch_ratio_3d


def _flatten_landmarks(landmarks: Sequence[Any] | None) -> list[float]:
    if not landmarks or len(landmarks) < 21:
        return [0.0] * 63
    out: list[float] = []
    for i in range(21):
        pt = landmarks[i]
        out.append(float(pt.x))
        out.append(float(pt.y))
        out.append(float(pt.z))
    return out


def pack_packet(sequence: int, fps: float, hands: Sequence[ProcessedHand]) -> bytes:
    """Pack header and up to 2 detected hands into a little-endian HM02 UDP packet."""
    clamped = hands[:2]
    chunks = [HEADER_STRUCT.pack(MAGIC, sequence & 0xFFFFFFFF, float(fps), len(clamped))]
    for hand in clamped:
        flat_lm = _flatten_landmarks(hand.landmarks)
        flat_wlm = _flatten_landmarks(hand.world_landmarks)
        chunks.append(
            HAND_STRUCT.pack(
                hand.handedness_id & 0xFF,
                hand.gesture_id & 0xFF,
                float(hand.pinch_strength),
                *flat_lm,
                *flat_wlm,
            )
        )
    return b"".join(chunks)


def ensure_model_file(model_path: Path) -> Path:
    """Download the float16 HandLandmarker task bundle atomically if missing."""
    if model_path.is_file() and model_path.stat().st_size > 0:
        return model_path

    model_path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = model_path.with_suffix(".task.tmp")
    print(f"[HandMagic] MediaPipe modeli indiriliyor: {MODEL_URL}")
    try:
        urllib.request.urlretrieve(MODEL_URL, tmp_path)
        os.replace(tmp_path, model_path)
    except Exception:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass
        raise
    print(f"[HandMagic] Model hazir: {model_path}")
    return model_path


class HandDetector:
    """Wrapper around MediaPipe Tasks HandLandmarker (VIDEO) with Solutions fallback."""

    def __init__(self, backend: str = "auto", model_path: Path | None = None) -> None:
        self.mode: str = ""
        self._landmarker: Any = None
        self._solutions_hands: Any = None
        self._last_ts_ms: int = 0

        if model_path is None:
            model_path = Path(__file__).resolve().parent / "models" / "hand_landmarker.task"

        if backend in ("auto", "tasks"):
            try:
                self._init_tasks(model_path)
                return
            except Exception as exc:
                if backend == "tasks" or not hasattr(mp, "solutions"):
                    raise RuntimeError(f"MediaPipe HandLandmarker baslatilamadi: {exc}") from exc
                print(f"[HandMagic] Tasks API basarisiz ({exc}), solutions yedegine geciliyor...")

        if hasattr(mp, "solutions"):
            self._init_solutions()
            return

        raise RuntimeError("Bu MediaPipe surumunde ne Tasks API ne de Solutions API bulunamadi.")

    def _init_tasks(self, model_path: Path) -> None:
        from mediapipe.tasks.python import BaseOptions
        from mediapipe.tasks.python.vision import (
            HandLandmarker,
            HandLandmarkerOptions,
            RunningMode,
        )

        resolved_model = ensure_model_file(model_path)
        options = HandLandmarkerOptions(
            base_options=BaseOptions(model_asset_path=str(resolved_model)),
            running_mode=RunningMode.VIDEO,
            num_hands=2,
            min_hand_detection_confidence=0.55,
            min_hand_presence_confidence=0.55,
            min_tracking_confidence=0.50,
        )
        self._landmarker = HandLandmarker.create_from_options(options)
        self.mode = "tasks-video-float16"

    def _init_solutions(self) -> None:
        self._solutions_hands = mp.solutions.hands.Hands(
            static_image_mode=False,
            max_num_hands=2,
            model_complexity=0,
            min_detection_confidence=0.55,
            min_tracking_confidence=0.50,
        )
        self.mode = "solutions-complexity0"

    def detect(self, rgb_frame: np.ndarray, now_ms: float) -> list[DetectedHand]:
        hands: list[DetectedHand] = []

        if self._landmarker is not None:
            ts_ms = max(self._last_ts_ms + 1, int(now_ms))
            self._last_ts_ms = ts_ms
            mp_image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb_frame)
            result = self._landmarker.detect_for_video(mp_image, ts_ms)

            lm_list = result.hand_landmarks or []
            wlm_list = result.hand_world_landmarks or []
            handed_list = result.handedness or []

            for idx, lm in enumerate(lm_list[:2]):
                handed_id = 0
                if idx < len(handed_list) and handed_list[idx]:
                    cat = handed_list[idx][0]
                    label = (getattr(cat, "category_name", "") or getattr(cat, "display_name", "")).strip().lower()
                    handed_id = 1 if label == "right" else 0
                wlm = wlm_list[idx] if idx < len(wlm_list) else None
                hands.append(DetectedHand(handedness_id=handed_id, landmarks=lm, world_landmarks=wlm))
            return hands

        if self._solutions_hands is not None:
            result = self._solutions_hands.process(rgb_frame)
            lm_list = result.multi_hand_landmarks or []
            wlm_list = result.multi_hand_world_landmarks or []
            handed_list = result.multi_handedness or []

            for idx, lm_wrapper in enumerate(lm_list[:2]):
                handed_id = 0
                if idx < len(handed_list) and handed_list[idx].classification:
                    label = handed_list[idx].classification[0].label.strip().lower()
                    handed_id = 1 if label == "right" else 0
                wlm = wlm_list[idx].landmark if idx < len(wlm_list) else None
                hands.append(
                    DetectedHand(
                        handedness_id=handed_id,
                        landmarks=lm_wrapper.landmark,
                        world_landmarks=wlm,
                    )
                )
            return hands

        return hands

    def close(self) -> None:
        if self._landmarker is not None:
            try:
                self._landmarker.close()
            except Exception:
                pass
            self._landmarker = None
        if self._solutions_hands is not None:
            try:
                self._solutions_hands.close()
            except Exception:
                pass
            self._solutions_hands = None


def open_camera(camera_index: int, width: int, height: int, target_fps: int) -> cv2.VideoCapture:
    """Open camera with platform-specific low-latency backend and fallback."""
    cap: cv2.VideoCapture | None = None

    if sys.platform.startswith("win"):
        cap = cv2.VideoCapture(camera_index, cv2.CAP_DSHOW)
        if not cap.isOpened():
            cap.release()
            cap = cv2.VideoCapture(camera_index)
    elif sys.platform == "darwin":
        cap = cv2.VideoCapture(camera_index, cv2.CAP_AVFOUNDATION)
        if not cap.isOpened():
            cap.release()
            print(
                "[HandMagic] macOS kamera izni bekleniyor... Ekranda izin penceresi ciktiysa "
                "'Izin Ver'e tiklayin (veya Sistem Ayarlari > Gizlilik ve Guvenlik > Kamera > "
                "Terminal iznini acin). 15 sn bekleniyor...",
                flush=True,
            )
            for _ in range(15):
                time.sleep(1.0)
                cap = cv2.VideoCapture(camera_index, cv2.CAP_AVFOUNDATION)
                if cap.isOpened():
                    break
                cap.release()
            if not cap.isOpened():
                cap = cv2.VideoCapture(camera_index)
    else:
        cap = cv2.VideoCapture(camera_index)

    if not cap.isOpened():
        cap.release()
        if sys.platform == "darwin":
            raise RuntimeError(
                f"Kamera acilamadi (index={camera_index}). macOS'ta Terminal/IDE kamera izni "
                "verilmemis olabilir: Sistem Ayarlari > Gizlilik ve Guvenlik > Kamera "
                "(veya `open \"x-apple.systempreferences:com.apple.preference.security?Privacy_Camera\"`). "
                "Farkli bir kamera icin `--camera 1` deneyebilirsiniz."
            )
        raise RuntimeError(f"Kamera acilamadi (index={camera_index}).")

    cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)
    if not sys.platform == "darwin":
        cap.set(cv2.CAP_PROP_FOURCC, cv2.VideoWriter_fourcc(*"MJPG"))
    cap.set(cv2.CAP_PROP_FRAME_WIDTH, width)
    cap.set(cv2.CAP_PROP_FRAME_HEIGHT, height)
    cap.set(cv2.CAP_PROP_FPS, target_fps)
    cap.set(cv2.CAP_PROP_BUFFERSIZE, 1)

    return cap


def draw_preview(
    frame: np.ndarray,
    processed_hands: Sequence[ProcessedHand],
    fps: float,
    sequence: int,
) -> None:
    """Draw lightweight skeleton overlay, pinch/point markers, and FPS HUD."""
    h, w = frame.shape[:2]

    for hand in processed_hands:
        lm = hand.landmarks
        color = GESTURE_BGR_COLORS.get(hand.gesture_id, (248, 189, 56))
        pts = [(int(lm[i].x * w), int(lm[i].y * h)) for i in range(21)]

        for a, b in HAND_CONNECTIONS:
            cv2.line(frame, pts[a], pts[b], color, 2, cv2.LINE_AA)

        for idx, (px, py) in enumerate(pts):
            is_tip = idx in (4, 8, 12, 16, 20)
            cv2.circle(frame, (px, py), 5 if is_tip else 3, (255, 255, 255) if is_tip else color, -1)

        if hand.gesture_id == GESTURE_PINCH:
            cx = (pts[4][0] + pts[8][0]) // 2
            cy = (pts[4][1] + pts[8][1]) // 2
            cv2.circle(frame, (cx, cy), 14, (71, 224, 253), 2, cv2.LINE_AA)
        elif hand.gesture_id == GESTURE_POINT:
            cv2.circle(frame, pts[8], 12, (21, 204, 250), 2, cv2.LINE_AA)

        label = "R" if hand.handedness_id == 1 else "L"
        gname = GESTURE_NAMES[hand.gesture_id]
        wx, wy = pts[0]
        cv2.putText(
            frame,
            f"{label}:{gname} pinch3D:{hand.pinch_ratio_3d:.2f}",
            (max(8, wx - 40), max(24, wy - 12)),
            cv2.FONT_HERSHEY_SIMPLEX,
            0.55,
            color,
            2,
            cv2.LINE_AA,
        )

    if processed_hands:
        pinch_info = " ".join(
            f"{'R' if hd.handedness_id == 1 else 'L'}:{hd.pinch_ratio_3d:.2f}"
            for hd in processed_hands
        )
    else:
        pinch_info = "--"

    hud = f"FPS: {fps:.1f} | Hands: {len(processed_hands)} | pinch3D: {pinch_info} | [q] Quit"
    cv2.rectangle(frame, (6, 6), (min(w - 6, 560), 34), (10, 14, 24), -1)
    cv2.putText(frame, hud, (12, 26), cv2.FONT_HERSHEY_SIMPLEX, 0.55, (240, 244, 252), 1, cv2.LINE_AA)


def process_detected_hands(
    detections: Sequence[DetectedHand],
    aspect: float,
    hand_states: dict[int, HandGestureState],
    now_ms: float,
) -> list[ProcessedHand]:
    """Classify gestures per hand with independent state slots and grace-window cleanup."""
    processed: list[ProcessedHand] = []
    used_slots: set[int] = set()

    for det in detections[:2]:
        slot = det.handedness_id
        if slot in used_slots:
            slot = 1 - slot
        used_slots.add(slot)

        state = hand_states[slot]
        gesture_id, pinch_strength, pinch_ratio_3d = classify_hand_gesture(
            det.landmarks, det.world_landmarks, aspect, state, now_ms
        )
        processed.append(
            ProcessedHand(
                handedness_id=det.handedness_id,
                gesture_id=gesture_id,
                pinch_strength=pinch_strength,
                landmarks=det.landmarks,
                world_landmarks=det.world_landmarks,
                pinch_ratio_3d=pinch_ratio_3d,
            )
        )

    for slot, state in hand_states.items():
        if slot not in used_slots and state.last_seen_ms > 0.0:
            if (now_ms - state.last_seen_ms) > HAND_LOST_GRACE_MS:
                state.reset()

    return processed


def parse_args(argv: Sequence[str] | None = None) -> argparse.Namespace:
    parser = argparse.ArgumentParser(
        description="Laptop kamerasi icin ultra dusuk gecikmeli MediaPipe Binary UDP el takip araci"
    )
    parser.add_argument("--camera", type=int, default=0, help="Kamera indeksi (varsayilan: 0)")
    parser.add_argument("--width", type=int, default=640, help="Istek genisligi (varsayilan: 640)")
    parser.add_argument("--height", type=int, default=480, help="Istek yuksekligi (varsayilan: 480)")
    parser.add_argument("--fps", type=int, default=60, help="Istek FPS degeri (varsayilan: 60)")
    parser.add_argument("--host", default=DEFAULT_HOST, help=f"UDP hedef IP (varsayilan: {DEFAULT_HOST})")
    parser.add_argument("--port", type=int, default=DEFAULT_PORT, help=f"UDP hedef port (varsayilan: {DEFAULT_PORT})")
    parser.add_argument("--preview", action="store_true", help="OpenCV penceresinde FPS + iskelet goster")
    parser.add_argument("--no-mirror", action="store_true", help="Yatay aynalamayi kapat")
    parser.add_argument("--model", type=Path, default=None, help="Ozel hand_landmarker.task model yolu")
    parser.add_argument(
        "--backend",
        choices=("auto", "tasks", "solutions"),
        default="auto",
        help="MediaPipe calisma modu (varsayilan: auto)",
    )
    return parser.parse_args(argv)


def main(argv: Sequence[str] | None = None) -> int:
    args = parse_args(argv)

    detector = HandDetector(backend=args.backend, model_path=args.model)
    cap = open_camera(args.camera, args.width, args.height, args.fps)
    sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    target_addr = (args.host, args.port)

    actual_w = int(cap.get(cv2.CAP_PROP_FRAME_WIDTH))
    actual_h = int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT))
    actual_fps = cap.get(cv2.CAP_PROP_FPS)
    print(
        f"[HandMagic] Baslatildi | Kamera: {actual_w}x{actual_h}@{actual_fps:.0f}fps | "
        f"Mode: {detector.mode} | UDP -> {args.host}:{args.port} | Preview: {args.preview}"
    )

    hand_states = {0: HandGestureState(), 1: HandGestureState()}
    sequence = 0
    fps_counter = 0
    fps_window_start = time.perf_counter()
    current_fps = 0.0
    last_log_time = fps_window_start

    try:
        while True:
            ok, frame = cap.read()
            if not ok or frame is None:
                continue

            if not args.no_mirror:
                frame = cv2.flip(frame, 1)

            now = time.perf_counter()
            now_ms = now * 1000.0

            fps_counter += 1
            elapsed = now - fps_window_start
            if elapsed >= 0.5:
                current_fps = fps_counter / elapsed
                fps_counter = 0
                fps_window_start = now

            rgb_frame = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
            detections = detector.detect(rgb_frame, now_ms)

            h, w = frame.shape[:2]
            aspect = w / max(1, h)
            processed_hands = process_detected_hands(detections, aspect, hand_states, now_ms)

            sequence = (sequence + 1) & 0xFFFFFFFF
            packet = pack_packet(sequence, current_fps, processed_hands)
            try:
                sock.sendto(packet, target_addr)
            except OSError:
                # Ignore transient ICMP Port Unreachable errors when Unity is not listening yet.
                pass

            if args.preview:
                draw_preview(frame, processed_hands, current_fps, sequence)
                cv2.imshow(WINDOW_NAME, frame)
                key = cv2.waitKey(1) & 0xFF
                if key in (ord("q"), ord("Q"), 27):
                    break
                if cv2.getWindowProperty(WINDOW_NAME, cv2.WND_PROP_VISIBLE) < 1:
                    break
            elif (now - last_log_time) >= 1.0:
                last_log_time = now
                if processed_hands:
                    summary = ", ".join(
                        f"{'R' if hd.handedness_id == 1 else 'L'}:{GESTURE_NAMES[hd.gesture_id]}"
                        f"(pinch3D={hd.pinch_ratio_3d:.2f})"
                        for hd in processed_hands
                    )
                else:
                    summary = "NONE"
                print(
                    f"[HandMagic] FPS={current_fps:5.1f} | Hands={len(processed_hands)} | "
                    f"{summary} | Seq={sequence}",
                    flush=True,
                )
    except KeyboardInterrupt:
        print("\n[HandMagic] Durduruldu (Ctrl+C).")
    finally:
        cap.release()
        detector.close()
        sock.close()
        if args.preview:
            cv2.destroyAllWindows()

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
