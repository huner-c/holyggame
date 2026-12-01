@echo off
setlocal enabledelayedexpansion

cd /d "%~dp0"

set "VENV_DIR=.venv"
set "VENV_PY=%VENV_DIR%\Scripts\python.exe"

if not exist "%VENV_PY%" (
    echo [HandMagic] Sanal ortam olusturuluyor...
    where py >nul 2>&1
    if %errorlevel%==0 (
        py -3 -m venv "%VENV_DIR%"
    ) else (
        python -m venv "%VENV_DIR%"
    )
    if errorlevel 1 (
        echo [HandMagic] HATA: Python venv olusturulamadi. Python 3.10-3.12 kurulu ve PATH'te oldugundan emin olun.
        pause
        exit /b 1
    )
)

"%VENV_PY%" -c "import cv2, mediapipe, numpy" >nul 2>&1
if errorlevel 1 (
    echo [HandMagic] Bagimliliklar yukleniyor ^(requirements.txt^)...
    "%VENV_PY%" -m pip install --upgrade pip >nul 2>&1
    "%VENV_PY%" -m pip install -r requirements.txt
    if errorlevel 1 (
        echo [HandMagic] HATA: Bagimliliklar yuklenemedi.
        pause
        exit /b 1
    )
)

echo [HandMagic] Binary UDP Tracker baslatiliyor...
"%VENV_PY%" hand_tracker_udp.py %*
set "EXIT_CODE=%errorlevel%"
if not "%EXIT_CODE%"=="0" (
    echo [HandMagic] Tracker hata ile kapandi ^(kod: %EXIT_CODE%^).
    pause
)
exit /b %EXIT_CODE%
