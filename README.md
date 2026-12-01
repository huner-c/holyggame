# holyggame (`cameralp`) — Phone Camera Hand Tracking & 3D Mesh Slicing Test

Unity 6 URP (`6000.6.5f1`) prototipi: Android telefon kamerası + tarayıcı tabanlı **MediaPipe HandLandmarker** ile gerçek zamanlı 21-eklemli el takibi, 3D uzaysal kesme (mesh slicing) ve telekinezi testi.

## Nasıl Çalışır?
- **Telefon Tarayıcı Uygulaması (`cameralp/Assets/HandMagicTest/Web/hand_tracker.html`):** `@mediapipe/tasks-vision@0.10.18` kullanarak telefon kamerasından 21 el eklemini çıkarır (`GPU` → `CPU` otomatik yedekli) ve `POST /hand` ile Unity'ye aktarır.
- **Unity Sunucusu (`HandTrackingServer.cs`):** `8765` portunda çift yığın (IPv4 + IPv6) HTTP dinleyicisi açar; `GET /`, `GET /ping` ve `POST /hand` uçlarını sunar.
- **3D El & Büyü Mekaniği (`HandMagicController.cs`, `SimpleMeshSlicer.cs`):** El iskeletini sahneye yansıtır ve jestlere göre objeleri düzlem boyunca ikiye böler, kesilen parçalara fizik + iç kesit materyali uygular.

## Hızlı Kurulum (Kablosuz ADB)
1. Telefonu USB ile bağla (USB Hata Ayıklama açık):
   ```bat
   adb tcpip 5555
   adb connect <TELEFON_IP>:5555
   adb -s <TELEFON_IP>:5555 reverse tcp:8765 tcp:8765
   ```
   *(Varsayılan IP için `connect_phone_wifi.bat` dosyasını çalıştırabilirsin.)*
2. `cameralp` projesini **Unity 6 (`6000.6.5f1`)** ile açıp `Assets/Scenes/SampleScene.unity` sahnesinde **Play**'e bas.
3. Telefon Chrome'da **`http://127.0.0.1:8765`** adresini aç ve kamera izni ver.

## Kontroller
- **POINT (İşaret Parmağı):** Parmak ucu kıvılcımı
- **PINCH (Başparmak + İşaret Parmağı) + Sürükle + Bırak:** Objeleri (monolit, kule, tepe, yüzen küpler) ikiye kes
- **FIST (Yumruk):** Kesilen parçaları eline doğru çek
- **OPEN (Yumruktan sonra elini aç):** Parçaları ileri fırlat / patlat
- **Yedek:** Mouse ile sürükle-bırak kesme yapar; **`R`** tuşu sahneyi sıfırlar
