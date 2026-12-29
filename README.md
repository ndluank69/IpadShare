<div align="center">
<img src="local.IpadMonitor.svg" width="96" alt="">

# Màn hình iPad

**Biến iPad thành màn hình thứ hai của laptop Ubuntu hoặc Windows 11, qua cáp USB.**

Có cảm ứng, tự xoay, tự nối lại, không cần Wi-Fi.
</div>

> **English:** Use an iPad as a second monitor for Ubuntu (GNOME 50, Wayland) or Windows 11 over
> USB, with touch, scrolling, rotation and auto-reconnect. The iPad runs the free
> [OpenDisplay](https://apps.apple.com/us/app/opendisplay/id6780264891) app. Install with
> `./install.sh` on Ubuntu or `windows\install.ps1` on Windows. The interface is in Vietnamese.

**Cài đặt:** [Windows 11](#cài-trên-windows-11) · [Ubuntu](#cài-trên-ubuntu)

## Cần có

| | |
|---|---|
| **Laptop Windows** | Windows 11 bản x64, card đồ họa nén được H.264 (Intel, AMD, NVIDIA đời gần đây) |
| **Laptop Ubuntu** | Ubuntu 26.04 (GNOME 50, Wayland), card đồ họa nén được H.264 qua VA-API |
| **iPad** | App miễn phí [OpenDisplay](https://apps.apple.com/us/app/opendisplay/id6780264891) từ App Store |
| **Cáp** | Cáp USB **truyền được dữ liệu**, không phải loại chỉ sạc |

Mới thử trên laptop Intel Iris Xe với iPad 2360×1640. Máy khác có thể chạy nhưng chưa được kiểm chứng.

## Cài đặt

### Cài trên Windows 11

**Cài từ GitHub Releases** nếu bản phát hành có `IpadShare-Setup.exe`. Tải file này và `IpadShare-Setup.exe.sha256` cùng phiên bản. Dùng `Get-FileHash .\IpadShare-Setup.exe -Algorithm SHA256` để đối chiếu trước khi chạy. Thoát bản cũ ở khay hệ thống rồi mở bộ cài. Bộ cài có sẵn .NET Desktop x64, không cần Git hay .NET SDK. Với iPhone/iPad, vẫn cần Apple Devices, cáp truyền dữ liệu và OpenDisplay.

Máy chưa có driver cần Internet để tải Virtual Display Driver 25.7.23 từ GitHub. Trình cài kiểm tra SHA-256 trước khi yêu cầu quyền quản trị. Nếu cập nhật mode cho driver hiện có, khởi động lại Windows để driver đọc cấu hình. Nhấn **Win**, gõ **IpadShare**. Mỗi lần cài tạo thư mục riêng trong `%LOCALAPPDATA%\Programs\IpadShare` và trỏ lối tắt đến bản vừa cài. Nếu đã bật tự chạy khi đăng nhập, mục này sẽ trỏ đến bản mới.

Windows ưu tiên độ phân giải gốc, sau đó tìm độ phân giải cùng chiều vừa màn hình và tương thích H.264. Với 14 Pro Max, cấu hình bổ sung 1290 × 2796 và 2796 × 1290. Khi thiếu mode, độ nét có thể giảm. Không đảm bảo mọi điện thoại đều có mode phù hợp.

Android qua USB đang thử nghiệm. Cần Android SDK Platform-Tools có sẵn trong SDK hoặc PATH và thiết bị đã cấp quyền ADB. Bộ cài không phân phối kèm ADB.

**Cài từ mã nguồn** theo các bước dưới đây. Để tự đóng gói bản phát hành, xem [hướng dẫn build](windows/setup/README.md).

**Bước 1.** Cài app **Apple Devices** từ Microsoft Store, để máy nói chuyện được với iPad qua cáp.

**Bước 2.** Mở **Terminal** (PowerShell), cài Git và .NET SDK 9:

```powershell
winget install Git.Git
winget install Microsoft.DotNet.SDK.9
```

**Bước 3.** Cắm iPad, mở khóa, chọn **Tin cậy**, rồi mở app OpenDisplay. Làm trước bước 4 để driver
có đúng cỡ màn hình của iPad.

**Bước 4.** Đóng Terminal, mở lại (để nhận Git và .NET vừa cài), rồi chạy:

```powershell
git clone https://github.com/ndluank69/IpadShare.git
cd IpadShare
powershell -ExecutionPolicy Bypass -File windows\install.ps1
```

Bấm **Yes** khi Windows hỏi quyền quản trị: bước đó cài driver màn hình ảo
[Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver). Màn hình có thể nháy
một lần. Khi hiện chữ **Xong**, chọn thiết bị trong hộp thoại trên Windows và cho phép kết nối.
Bạn có thể cho phép một lần hoặc ghi nhớ thiết bị có định danh ổn định.
Để thu hồi quyền, mở **Thiết bị** trong cửa sổ Màn hình iPad.

### Cài trên Ubuntu

**Bước 1.** Mở Terminal và chạy:

```sh
sudo apt install -y git
git clone https://github.com/ndluank69/IpadShare.git
cd IpadShare
./install.sh
```

Nhập mật khẩu khi được hỏi. Đừng chạy cả script bằng `sudo`.

**Bước 2.** **Đăng xuất rồi đăng nhập lại một lần**, để bật con trỏ mượt và nút iPad.

**Bước 3.** Cắm iPad, mở khóa, chọn **Tin cậy**, rồi mở app OpenDisplay.

### Cập nhật

Trong thư mục đã tải về, chạy `git pull` rồi chạy lại lệnh cài ở trên. Thiết lập được giữ nguyên. Nếu
bạn đã xóa thư mục đó thì tải lại như lúc đầu.

## Hướng dẫn sử dụng

### 1. Kết nối

![Cắm cáp USB và mở khóa iPad, mở app OpenDisplay, rồi hình tự lên sau vài giây](docs/cac-buoc.svg)

Mặc định iPad nằm **bên phải** laptop: đưa chuột qua mép phải là sang iPad. Từ lần sau chỉ cần cắm
cáp và mở OpenDisplay, vì phần kết nối tự chạy khi bạn đăng nhập.

### 2. Xem trạng thái

- **Windows:** bấm biểu tượng iPad ở khay hệ thống (có thể nằm sau mũi tên **^**).
- **Ubuntu:** nhấn phím `Super`, gõ **iPad**, mở **Màn hình iPad**.

![Ba trạng thái của cửa sổ: đã kết nối, đang chờ iPad, đang tắt](docs/trang-thai.png)

| Màu | Trạng thái | Bạn cần làm |
|---|---|---|
| 🟢 Xanh lá | Đã kết nối | Không cần làm gì |
| 🟠 Cam | Đang chờ iPad | Làm theo dòng chữ ngay bên dưới |
| ⚪ Xám | Đang tắt | Gạt công tắc để bật |

Đóng cửa sổ này **không** làm ngắt iPad.

### 3. Điều khiển bằng cảm ứng

![Chạm một ngón để bấm, chạm rồi kéo để di chuyển, vuốt hai ngón để cuộn, xoay iPad để đổi chiều](docs/cu-chi.svg)

**Trên Windows**, mở **Điều khiển** để chọn chế độ.

- **Cảm ứng độc lập** là mặc định. Windows có thể chuyển thao tác chạm thành chuột tùy ứng dụng.
- **Con trỏ ảo (thử nghiệm)** gửi lệnh trực tiếp đến cửa sổ. Một số ứng dụng bỏ qua lệnh hoặc thay đổi tiêu điểm. Hai màn hình vẫn dùng chung một phiên Windows.
- **Giả lập chuột truyền thống** di chuyển chuột hệ thống như bản cũ.
- **Chỉ xem** tắt thao tác điều khiển từ thiết bị.

Ở hai chế độ đầu, chạm để chọn vùng rồi vuốt hai ngón để cuộn. Khi chưa có điểm chạm, ứng dụng dùng giữa màn hình phụ.

### 4. Tùy chỉnh

Trên Windows, vào **Hình ảnh** để chọn 15, 30 hoặc 60 FPS và bitrate từ 5 đến 100 Mbps.
Mặc định là 60 FPS, 18 Mbps. Tùy chọn tự giảm bitrate khi nghẽn mặc định tắt và phụ thuộc bộ nén.
Trang **Hiệu năng** hiển thị số liệu của phiên. Dấu "—" nghĩa là chưa có dữ liệu.


| Muốn | Trên Windows | Trên Ubuntu |
|---|---|---|
| Đặt iPad bên trái, phải, trên hoặc dưới | **Settings → System → Display**, kéo ô màn hình iPad | **Settings → Displays**, kéo ô màn hình iPad |
| Chữ to hoặc nhỏ hơn | Cũng ở đó, chọn iPad, đổi **Scale** | Cũng ở đó, chọn iPad, đổi **Scale** |
| Bật/tắt nhanh | Chuột phải biểu tượng iPad ở khay | Nút **iPad** trong menu góc trên bên phải |

Vị trí và tỉ lệ được nhớ cho những lần nối sau.

**Trên Windows, cửa sổ nằm vắt ngang hai màn hình bị to nhỏ khác nhau?** Windows chỉ vẽ mỗi cửa sổ theo
một tỉ lệ. Mở cửa sổ **Màn hình iPad** và chọn:

| Khớp cỡ với laptop | Kết quả |
|---|---|
| Bật | Kéo cửa sổ qua lại không bị đổi cỡ, nhưng hình trên iPad kém nét hơn |
| Tắt (mặc định) | iPad nét nhất, nhưng phần cửa sổ nằm bên laptop trông to lên |

### 5. Khóa máy, ngủ và gập nắp (Ubuntu)

- **Khóa hoặc cho laptop ngủ:** iPad tạm mất hình, rồi tự có lại vài giây sau khi bạn mở khóa.
- **Ngủ lâu:** nếu iPad cũng đã khóa, hãy mở khóa iPad và mở lại OpenDisplay.
- ⚠️ **Gập nắp khi iPad còn cắm thì laptop không ngủ**, vì GNOME coi iPad là màn hình ngoài. Hãy rút
  cáp hoặc chọn **Tạm ngưng** trước khi cất laptop vào túi, để máy khỏi nóng và hao pin.

## Khi gặp trục trặc

| Hiện tượng | Cách xử lý |
|---|---|
| Báo cắm cáp dù đã cắm | Mở khóa iPad, chọn **Tin cậy**, hoặc thử cáp khác |
| Báo mở OpenDisplay | Mở app trên iPad và để app ở phía trước |

**Trên Windows**

| Hiện tượng | Cách xử lý |
|---|---|
| Báo cài app Apple Devices | Cài app đó từ Microsoft Store, mở lên một lần rồi cắm lại iPad |
| Báo chưa có màn hình ảo, hoặc màn hình ảo không có cỡ phù hợp | Cắm iPad, mở OpenDisplay, rồi chạy lại `install.ps1` |
| Bật **Khớp cỡ với laptop** mà không đổi | Cũng chạy lại `install.ps1` khi iPad đang cắm |

Xem nhật ký: chuột phải vào biểu tượng iPad ở khay, chọn **Xem nhật ký**.

**Trên Ubuntu**

| Hiện tượng | Cách xử lý |
|---|---|
| Báo GNOME đang chặn chia sẻ màn hình | Mở khóa laptop. Nếu vẫn bị, đăng xuất rồi đăng nhập lại |
| Vẫn bị chặn sau mỗi lần khóa máy | Tắt tiện ích GNOME của app Any Display nếu có cài; nó có thể gây kẹt quyền chia sẻ |
| Con trỏ giật khi hình đứng yên | Đăng xuất rồi đăng nhập lại để GNOME nạp tiện ích đi kèm |

Xem nhật ký: `journalctl --user -u ipad-monitor -n 30`

## Giới hạn hiện tại

- Chưa có âm thanh, Apple Pencil, bấm chuột phải bằng cảm ứng và kết nối Wi-Fi.
- Khi iPad chia đôi màn hình, hình thu nhỏ lại và có viền đen.
- Khi rút cáp, cửa sổ trên iPad chuyển về laptop.
- **Windows:** cuộn không trôi theo quán tính sau khi nhấc tay. Chạm không tác dụng lên cửa sổ chạy bằng
  quyền quản trị, như Task Manager. Chưa thử kỹ việc khóa máy và ngủ.
- **Ubuntu:** khi xoay iPad, cửa sổ đang toàn màn hình (F11, video) bị GNOME đưa về laptop. GNOME hiện
  nút chia sẻ màn hình trên thanh trên cùng trong lúc dùng, vì iPad điều khiển được chuột.

## Gỡ cài đặt

### Gỡ trên Windows

Bản Setup.exe dùng thư mục riêng. Để quay lại bản cũ, thoát IpadShare, tắt tự chạy của bản mới trước khi thoát nếu đã bật, rồi mở bản cũ. Giữ driver khi có ứng dụng khác cùng sử dụng.

Chỉ dùng lệnh dưới đây cho bản cài qua install.ps1. Lệnh có thể gỡ cả driver và dữ liệu cấu hình dùng chung.

```powershell
powershell -ExecutionPolicy Bypass -File windows\uninstall.ps1
```

### Gỡ trên Ubuntu

```sh
systemctl --user disable --now ipad-monitor
gnome-extensions disable ipad-monitor@local
rm -r ~/.local/share/ipad-monitor ~/.local/share/gnome-shell/extensions/ipad-monitor@local
rm -f ~/.config/systemd/user/ipad-monitor.service ~/.config/ipad-monitor.json
rm -f ~/.local/share/applications/local.IpadMonitor.desktop
rm -f ~/.local/share/icons/hicolor/scalable/apps/local.IpadMonitor.svg
sudo systemctl disable usbmuxd-after-sleep
sudo rm /etc/systemd/system/usbmuxd-after-sleep.service
```

## Dành cho người muốn sửa mã

| Tệp | Việc |
|---|---|
| `ipad_monitor.py` | Dịch vụ nền: tạo màn hình ảo, nén video, nhận cảm ứng |
| `ipad_monitor_window.py` | Cửa sổ trạng thái |
| `gnome-extension/` | Con trỏ mượt và nút iPad trong Quick Settings |
| `usbmuxd-after-sleep.service` | Nhận lại iPad sau khi máy ngủ |
| `windows/` | Bản Windows (C#); tự kiểm tra: `dotnet run --project windows/tests` |
| `docs/windows.md` | Bản Windows hoạt động thế nào, và các lỗi đã gặp |
| `test_ipad_monitor.py` | Tự kiểm tra, không cần iPad: `python3 test_ipad_monitor.py` |

Hệ điều hành tạo màn hình ảo, GPU nén H.264, rồi hình đi qua dịch vụ USB (`usbmuxd` trên Ubuntu, dịch
vụ của Apple trên Windows) tới iPad theo
[giao thức OpenDisplay](https://github.com/peetzweg/opendisplay/blob/HEAD/PROTOCOL.md).

## Ghi công và giấy phép

App trên iPad và giao thức là của dự án [OpenDisplay](https://github.com/peetzweg/opendisplay).
Dự án này độc lập, không thuộc OpenDisplay hay Apple.

Phát hành theo giấy phép [GPL-3.0](LICENSE).
