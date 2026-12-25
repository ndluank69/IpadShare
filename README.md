<div align="center">
<img src="local.IpadMonitor.svg" width="96" alt="">

# Màn hình iPad

**Biến iPad thành màn hình thứ hai của laptop Ubuntu, qua cáp USB.**

Có cảm ứng, tự xoay, tự nối lại, không cần Wi-Fi.
</div>

> **English:** Use an iPad as a second monitor for Ubuntu (GNOME 50, Wayland) over USB, with
> touch, scrolling, rotation and auto-reconnect. The iPad runs the free
> [OpenDisplay](https://apps.apple.com/us/app/opendisplay/id6780264891) app. Install with
> `./install.sh`. The interface is in Vietnamese.

> **Dùng Windows?** Phần mềm này chỉ chạy trên Ubuntu. Hãy dùng
> [bản Windows của OpenDisplay](https://opendisplay.app/docs/windows/sender/) với cùng app trên iPad.
> Muốn tự làm bản Windows thì xem [ghi chú bàn giao](docs/windows.md).

## Cần có

| | |
|---|---|
| **Laptop** | Ubuntu 26.04 (GNOME 50, Wayland), card đồ họa nén được H.264 qua VA-API |
| **iPad** | App miễn phí [OpenDisplay](https://apps.apple.com/us/app/opendisplay/id6780264891) từ App Store |
| **Cáp** | Cáp USB **truyền được dữ liệu**, không phải loại chỉ sạc |

Mới thử trên một bộ máy: laptop Intel Iris Xe và iPad gen 11 (A16). Máy khác có thể chạy nhưng
chưa được kiểm chứng.

## Cài đặt

Mở Terminal và chạy:

```sh
sudo apt install -y git
git clone https://github.com/ndluank69/linux-to-ipad.git
cd linux-to-ipad
./install.sh
```

Sau đó **đăng xuất rồi đăng nhập lại một lần**. Cài xong có thể xóa thư mục vừa tải.

## Hướng dẫn sử dụng

### 1. Kết nối

![Cắm cáp USB và mở khóa iPad, mở app OpenDisplay, rồi hình tự lên sau vài giây](docs/cac-buoc.svg)

Mặc định iPad nằm **bên phải** laptop: đưa chuột qua mép phải là sang iPad. Từ lần sau chỉ cần cắm
cáp và mở OpenDisplay, vì phần kết nối tự chạy khi bạn đăng nhập.

### 2. Xem trạng thái

Nhấn phím `Super`, gõ **iPad**, mở **Màn hình iPad**:

![Ba trạng thái của cửa sổ: đã kết nối, đang chờ iPad, đang tắt](docs/trang-thai.png)

| Màu | Trạng thái | Bạn cần làm |
|---|---|---|
| 🟢 Xanh lá | Đã kết nối | Không cần làm gì |
| 🟠 Cam nhấp nháy | Đang chờ iPad | Làm theo dòng chữ ngay bên dưới |
| ⚪ Xám | Đang tắt | Gạt công tắc để bật |

Đóng cửa sổ này **không** làm ngắt iPad.

### 3. Điều khiển bằng cảm ứng

![Chạm một ngón để bấm, chạm rồi kéo để di chuyển, vuốt hai ngón để cuộn, xoay iPad để đổi chiều](docs/cu-chi.svg)

### 4. Tùy chỉnh

| Muốn | Cách làm |
|---|---|
| Đặt iPad bên trái, phải, trên hoặc dưới | **Settings → Displays**, kéo ô màn hình iPad |
| Chữ to hoặc nhỏ hơn | **Settings → Displays**, chọn iPad, đổi **Scale** |
| Bật/tắt nhanh | Nút **iPad** trong menu góc trên bên phải |

Vị trí và tỉ lệ được nhớ cho những lần nối sau.

### 5. Khóa máy, ngủ và gập nắp

- **Khóa hoặc cho laptop ngủ:** iPad tạm mất hình, rồi tự có lại vài giây sau khi bạn mở khóa.
- **Ngủ lâu:** nếu iPad cũng đã khóa, hãy mở khóa iPad và mở lại OpenDisplay.
- ⚠️ **Gập nắp khi iPad còn cắm thì laptop không ngủ**, vì GNOME coi iPad là màn hình ngoài. Hãy rút
  cáp hoặc chọn **Tạm ngưng** trước khi cất laptop vào túi, để máy khỏi nóng và hao pin.

## Khi gặp trục trặc

| Hiện tượng | Cách xử lý |
|---|---|
| Báo cắm cáp dù đã cắm | Mở khóa iPad, chọn **Tin cậy**, hoặc thử cáp khác |
| Báo mở OpenDisplay | Mở app trên iPad và để app ở phía trước |
| Báo GNOME đang chặn chia sẻ màn hình | Mở khóa laptop. Nếu vẫn bị, đăng xuất rồi đăng nhập lại |
| Vẫn bị chặn sau mỗi lần khóa máy | Tắt tiện ích GNOME của app Any Display nếu có cài; nó có thể gây kẹt quyền chia sẻ |
| Con trỏ giật khi hình đứng yên | Đăng xuất rồi đăng nhập lại để GNOME nạp tiện ích đi kèm |

Xem nhật ký khi cần báo lỗi:

```sh
journalctl --user -u ipad-monitor -n 30
```

## Giới hạn hiện tại

- Chưa có âm thanh, Apple Pencil, bấm chuột phải bằng cảm ứng và kết nối Wi-Fi.
- Khi iPad chia đôi màn hình, hình thu nhỏ lại và có viền đen.
- Khi xoay iPad, cửa sổ đang toàn màn hình (F11, video) bị GNOME đưa về laptop.
- Khi rút cáp, cửa sổ trên iPad chuyển về laptop.
- GNOME hiện nút chia sẻ màn hình trên thanh trên cùng trong lúc dùng, vì iPad điều khiển được chuột.

## Gỡ cài đặt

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
| `docs/windows.md` | Ghi chú để làm bản Windows |
| `test_ipad_monitor.py` | Tự kiểm tra, không cần iPad: `python3 test_ipad_monitor.py` |

GNOME tạo màn hình ảo, GPU nén H.264, rồi hình đi qua `usbmuxd` tới iPad theo
[giao thức OpenDisplay](https://github.com/peetzweg/opendisplay/blob/HEAD/PROTOCOL.md).

## Ghi công và giấy phép

App trên iPad và giao thức là của dự án [OpenDisplay](https://github.com/peetzweg/opendisplay).
Dự án này độc lập, không thuộc OpenDisplay hay Apple.

Phát hành theo giấy phép [GPL-3.0](LICENSE).
