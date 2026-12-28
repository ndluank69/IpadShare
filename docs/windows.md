# Bản Windows

Ghi chú cho người (hoặc trợ lý AI) sửa tiếp: mã nằm ở đâu, cách nói chuyện với iPad, và những lỗi đã
gặp trên cả hai hệ. Cách cài và dùng xem trong [README](../README.md#cài-trên-windows-11).

Đã thử ngày 25/12/2026 trên một bộ máy: Windows 11, Core i5-12500H (Intel Iris Xe và RTX 2050), iPad
2360×1640. Độ trễ app iPad báo: khoảng 14 ms khi hình ít đổi, 18 đến 21 ms khi chạy video.

## Kiểm tra bản Windows

Chạy từ thư mục gốc với .NET SDK 9 trên Windows.

```powershell
dotnet run --project windows/tests -c Release
dotnet run --project windows/tests-ui -c Release
dotnet build windows/IpadMonitor.csproj -c Release
```

Bộ test giao diện chạy trên cửa sổ thử, không kết nối thiết bị hay thay đổi driver.
Nó giả lập bước chọn cửa sổ đích. Cần thử thêm trên iOS với ứng dụng thực, khi xoay màn hình,
rút cáp giữa lúc kéo và khi thu hồi quyền trong phiên. Các số đo ở đầu bài thuộc bản trước.

## 1. Mã nằm ở đâu

Viết bằng C# (.NET 9), thư viện ngoài duy nhất là Vortice để gọi Direct3D và Media Foundation.

| Tệp trong `windows/` | Việc | Tương ứng bên Ubuntu |
|---|---|---|
| `Protocol.cs`, `Placement.cs`, `Status.cs` | Giao thức, đổi tọa độ, vị trí, lời trạng thái; không gọi Windows nên kiểm tra được | Các hàm đầu `ipad_monitor.py` |
| `Session.cs` | Một lần nối với iPad; `Service` chờ và nối lại | `Session`, `main` |
| `Video.cs` | Chụp (Desktop Duplication), đổi màu, nén H.264 trên GPU | PipeWire, GStreamer |
| `Displays.cs` | Gắn, gỡ, xoay, đặt chỗ màn hình ảo | Mutter `DisplayConfig` |
| `InputController.cs`, `InputLogic.cs`, `TouchInjection.cs`, `Pointer.cs`, `WindowCursor.cs`, `WindowScroll.cs` | Cảm ứng, cuộn và con trỏ | Mutter `RemoteDesktop`, Xcursor |
| `Program.cs`, `MainWindow.cs` | Khay hệ thống, cửa sổ | systemd, GTK |
| `Driver.cs`, `install.ps1` | Cài driver và chương trình | `install.sh` |

Tham số khi cần tìm lỗi: `--verbose` ghi độ trễ vào nhật ký, `--mirror` chiếu màn hình chính mà không
cần driver, `--quit` dừng bản đang chạy.

## 2. Bài học riêng của Windows

- **`AcquireNextFrame` giữ khóa của thiết bị D3D trong lúc chờ**, nên chặn luôn bộ nén: hình càng ít
  đổi thì càng trễ (hơn 100 ms). Chỉ gọi nó khi bộ nén đã rảnh.
- **Màn hình ảo vừa cài có thể bị Windows nhân đôi** thay vì mở rộng. Khi đó hai màn hình dùng chung
  một nguồn; phải chuyển sang nguồn còn trống mới thành màn hình phụ.
- **Khi kéo cửa sổ, Windows vẽ con trỏ thẳng vào hình**, nên iPad hiện hai con trỏ nếu vẫn gửi con trỏ
  riêng. `PointerPosition.Visible` của Desktop Duplication cho biết lúc nào như vậy.
- **Mỗi cửa sổ chỉ được vẽ theo một tỉ lệ.** Hai màn hình khác tỉ lệ thì phần vắt sang bên kia to nhỏ
  khác đi. "Khớp cỡ với laptop" cho iPad cùng tỉ lệ với laptop, ở độ phân giải thấp hơn.
- Sau khi đổi chế độ màn hình, Windows trễ khoảng 0,25 giây mới nhận lệnh chuột.
- Driver không tạo màn hình nào nếu có quá khoảng 85 chế độ, nên `Driver.cs` chỉ ghi cỡ của các đời
  iPad và chiếc đang cắm. iPad khác cỡ thì cắm vào rồi chạy lại `install.ps1`.
- Bộ nén đầu tiên của mỗi tiến trình mất 1 đến 2 giây để khởi động; các lần sau khoảng 0,1 giây.
- Windows 11 cho tiến trình không có cửa sổ chạy chậm lại; `KeepFullSpeed` tắt việc đó.
- Khóa máy hoặc hộp thoại UAC làm mất quyền chụp. Chương trình giữ kết nối và chụp lại sau.
- Defender có thể báo nhầm một dòng lệnh dài vừa tải tệp vừa có `ExecutionPolicy Bypass`. Chạy tệp
  `install.ps1` thì không bị (đã thử một máy).

## 3. Giao thức với iPad

Bản đầy đủ: [PROTOCOL.md](https://github.com/peetzweg/opendisplay/blob/HEAD/PROTOCOL.md) (đang dùng
`pv` 3). Dưới đây là phần tối thiểu để có hình.

### Kết nối

1. Hỏi usbmuxd `ListDevices`, chọn thiết bị có `ConnectionType` là `USB`.
2. Trên một socket **mới**, gửi `Connect` tới cổng 9000. `PortNumber` phải đảo byte: 9000 thành
   **10275**.
3. `Number` bằng 0 là thành công, và chính socket đó trở thành đường ống tới app. Khác 0 thường là
   app chưa mở.

Gói usbmuxd: 4 số nguyên 32 bit **little-endian** (tổng độ dài kể cả 16 byte đầu, `1`, `8`, số thứ
tự), rồi tới plist XML.

### Khung tin, cả hai chiều

`[độ dài, 4 byte, big-endian][nội dung]`. Nội dung là JSON hoặc một khung video.

JSON gửi sang iPad phải **dưới 32768 byte** và không chứa byte 0, nếu không iPad hiểu nhầm là video.
Vì vậy ảnh con trỏ PNG phải dưới 24000 byte.

### Trình tự

| Chiều | Tin | Ghi chú |
|---|---|---|
| iPad → máy | `hello` | Luôn là tin đầu. Kích thước ở `panel.pixelsWide/High`, theo chiều đang cầm |
| máy → iPad | `welcome` | `pv: 3, min: 1`. Trả lời **mọi** `hello` |
| máy → iPad | `streamConfig` | `codec: "h264", width, height, framesPerSecond` |
| máy → iPad | video | Khung đầu phải là IDR |
| hai chiều | `ping` | 2 giây một lần. Im lặng quá 5 giây là mất kết nối |
| máy → iPad | `pong` | Trả lại `t` của iPad, thêm `mt` là giờ máy tính bằng ms |
| iPad → máy | `kf` | iPad cần khung IDR ngay |
| iPad → máy | `touch` | `phase`: `began`, `moved`, `ended`, `cancelled`; `x`, `y` từ 0 đến 1 |
| iPad → máy | `scroll` | `dx`, `dy` theo điểm ảnh video, ngón đi xuống thì `dy` dương |
| iPad → máy | `sleeping`, `closing` | iPad khóa, hoặc app bị đóng |
| máy → iPad | `cursor` | `v` là 1 hoặc 0 (hiện/ẩn), `x`, `y` từ 0 đến 1 |
| máy → iPad | `cursorImg` | `png` base64; `nw`, `nh` theo cỡ màn hình; `ax`, `ay` theo cỡ ảnh |

### Khung video

`{"cap": ms, "snd": ms}` (giờ chụp, giờ gửi) rồi tới H.264 Annex B:

- Mã bắt đầu **luôn 4 byte** `00 00 00 01`, không dùng loại 3 byte.
- Mỗi IDR phải có SPS và PPS đứng trước.
- Một khung hình nằm trọn trong một tin, không dùng B-frame.
- Chiều rộng và cao là số chẵn.

## 4. Bài học từ bản Ubuntu

**Độ mượt**

- **Bộ nén có thể giữ lại khung hình.** Trên Ubuntu nó giữ 2 khung, thêm 33 ms. Sửa xong còn khoảng
  10 ms. Trên Windows, `CODECAPI_AVLowLatencyMode` giải quyết việc này: khoảng 8 ms một khung.
- **Khi chậm, bỏ khung thô trước khi nén**, đừng bỏ khung đã nén: bỏ khung đã nén làm hỏng hình cho
  tới IDR kế tiếp.
- **Gửi con trỏ riêng**, đừng vẽ vào video, để chuột không phải chờ nén hình.
- **Số khung/giây thay đổi theo nội dung** (phim 24 hình/giây thì ra 24), nên không dùng nó để kết
  luận bị giật. Hãy đếm khung bị mất và nhìn độ trễ.
- Cấu hình đang chạy tốt với iPad 2360×1640: 60 Hz, VBR 18 Mbps, yêu cầu khung khóa khi cần và đặt GOP khoảng hai giây.

**Kết nối**

- **Kiểm tra màn hình ảo sẵn sàng rồi mới gọi iPad.** Gọi trước rồi ngắt vì lỗi sẽ làm iPad nháy
  liên tục.
- **iPad chỉ nhận một máy gửi.** Hai bản cùng chạy sẽ giành nhau mãi, nên phải chặn chạy hai bản.
- **Sau khi máy ngủ**, dịch vụ USB có thể quên iPad dù cáp còn cắm. Phải thử khóa máy, ngủ ngắn và
  ngủ dài riêng từng việc.
- Đồng hồ máy được chỉnh lại sau khi ngủ, làm số độ trễ sai trong chốc lát. Hình không bị ảnh hưởng.

**Cảm ứng và xoay**

- App iPad tự phân biệt bấm, kéo và cuộn hai ngón, nhưng lệnh cuộn chỉ có độ dịch chuyển, không có vị trí từng ngón.
- iPad không báo lúc nhấc tay khi cuộn. Bản Ubuntu coi 60 ms không có tin là đã nhấc.
- Mất kết nối giữa lúc đang kéo thì phải **nhả nút chuột**.
- Xoay thì iPad gửi lại `hello` với kích thước đảo chiều; chờ khoảng 150 ms cho nó ổn định.
- **Đổi chế độ của màn hình ảo đang có**, đừng gỡ ra tạo lại, vì cửa sổ sẽ bị đẩy về màn hình chính.

## 5. Kiểm tra cáp trên Windows

Cài **Apple Devices** từ Microsoft Store, cắm iPad, chọn **Tin cậy**, mở OpenDisplay, rồi chạy đoạn
Python này. Nó không cần cài thêm gì và chỉ đọc lời chào của iPad:

```python
import json, plistlib, socket, struct

def read(sock, n):
    data = b""
    while len(data) < n:
        chunk = sock.recv(n - len(data))
        if not chunk:
            raise SystemExit("Connection closed")
        data += chunk
    return data

def usbmux(message):
    sock = socket.create_connection(("127.0.0.1", 27015), timeout=5)
    body = plistlib.dumps({"ProgName": "test", "ClientVersionString": "1", **message})
    sock.sendall(struct.pack("<IIII", 16 + len(body), 1, 8, 1) + body)
    size = struct.unpack("<I", read(sock, 4))[0]
    return sock, plistlib.loads(read(sock, size - 4)[12:])

devices = usbmux({"MessageType": "ListDevices"})[1]["DeviceList"]
usb = [d["DeviceID"] for d in devices if d["Properties"]["ConnectionType"] == "USB"]
if not usb:
    raise SystemExit("No iPad on USB")
sock, reply = usbmux({"MessageType": "Connect", "DeviceID": usb[0], "PortNumber": 10275})
if reply["Number"] != 0:
    raise SystemExit("Open the OpenDisplay app on the iPad")
hello = json.loads(read(sock, struct.unpack(">I", read(sock, 4))[0]))
print(hello["type"], hello.get("panel"))
```

Kết quả đúng có dạng `hello {'pixelsWide': 2360, 'pixelsHigh': 1640, ...}`. Báo lỗi kết nối tới cổng
27015 nghĩa là dịch vụ của Apple chưa chạy.

## 6. Chưa làm hoặc chưa thử

- Chưa thử thật: khóa máy, ngủ ngắn, ngủ dài, cắm thêm màn hình ngoài, và `uninstall.ps1`.
- Chưa có: quán tính khi cuộn, Apple Pencil, âm thanh, Wi-Fi, nén bằng CPU khi GPU không hỗ trợ.

Cách tạo thiết bị cho driver và gắn màn hình ảo phỏng theo bản Windows của
[OpenDisplay](https://github.com/peetzweg/opendisplay/tree/main/windows/sender), cùng giấy phép GPL-3.0.
