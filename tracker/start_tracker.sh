#!/usr/bin/env bash
set -euo pipefail

cd "$(dirname "$0")"

export PATH="$HOME/.local/bin:/opt/homebrew/bin:/usr/local/bin:$PATH"

VENV_DIR=".venv"
VENV_PY="$VENV_DIR/bin/python"

find_python() {
  if command -v python3 >/dev/null 2>&1; then
    command -v python3
  elif command -v python >/dev/null 2>&1; then
    command -v python
  else
    return 1
  fi
}

if [[ ! -x "$VENV_PY" ]]; then
  PY_BIN="$(find_python)" || {
    echo "[HandMagic] HATA: python3 veya python bulunamadi." >&2
    exit 1
  }
  echo "[HandMagic] Sanal ortam olusturuluyor ($PY_BIN)..."
  if command -v uv >/dev/null 2>&1; then
    uv venv "$VENV_DIR" --python "$PY_BIN"
  else
    "$PY_BIN" -m venv "$VENV_DIR"
  fi
fi

if ! "$VENV_PY" -c "import cv2, mediapipe, numpy" >/dev/null 2>&1; then
  echo "[HandMagic] Bagimliliklar yukleniyor (requirements.txt)..."
  if command -v uv >/dev/null 2>&1; then
    uv pip install --python "$VENV_PY" -r requirements.txt
  else
    "$VENV_PY" -m pip install --upgrade pip
    "$VENV_PY" -m pip install -r requirements.txt
  fi
fi

echo "[HandMagic] Binary UDP Tracker baslatiliyor..."
exec "$VENV_PY" hand_tracker_udp.py "$@"
