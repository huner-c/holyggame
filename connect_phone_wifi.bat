@echo off
adb start-server
adb connect 192.168.1.6:5555
adb -s 192.168.1.6:5555 reverse tcp:8765 tcp:8765
adb -s 192.168.1.6:5555 shell am start -a android.intent.action.VIEW -d "http://127.0.0.1:8765"
echo Baglanti ve port yonlendirme hazir.
pause
