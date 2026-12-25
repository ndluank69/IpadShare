# Làm bản cho Windows

Ghi chú bàn giao cho người (hoặc trợ lý AI) làm tiếp trên Windows: cách nói chuyện với iPad,
phần nào dùng lại được, và những lỗi đã gặp trên Ubuntu.

Trạng thái: **chưa có mã Windows nào trong kho này.** Phần nói về Windows lấy từ tài liệu và mã
của OpenDisplay, xem ngày 25/12/2026, chưa được thử với kho này.

## 1. Thử bản có sẵn trước

OpenDisplay đã có [bản Windows (beta)](https://opendisplay.app/docs/windows/sender/), dùng chung app
iPad, mã nguồn GPL-3.0 viết bằng Rust. Theo tài liệu của họ, bản này đã có:

- Màn hình phụ thật qua driver đã ký, chạy bằng USB hoặc Wi-Fi.
- Cảm ứng, cuộn, Apple Pencil, con trỏ gửi riêng, xoay màn hình.
- Cửa sổ và biểu tượng khay, nhớ vị trí màn hình, chạy cùng Windows.

Tức là gần hết những gì bản Ubuntu làm. Thử nó với iPad trước, ghi lại chỗ còn thiếu, rồi chọn:

| Kết quả thử | Nên làm |
|---|---|
| Đủ dùng | Không cần viết gì |
| Thiếu giao diện tiếng Việt hoặc vài tính năng | Sửa từ [mã của họ](https://github.com/peetzweg/opendisplay/tree/main/windows/sender) |
| Muốn tự làm để học | Theo các bước ở mục 6 |

Điểm vướng đã biết: tệp chưa ký nên SmartScreen cảnh báo, Smart App Control thì chặn hẳn; máy
Windows on Arm không tạo được màn hình phụ.

## 2. Bản Ubuntu được ghép thế nào

| Việc | Ubuntu (kho này) | Windows (cách OpenDisplay làm) |
|---|---|---|
| Nối USB | `usbmuxd`, socket `/run/usbmuxd` | Apple Mobile Device Service, TCP `127.0.0.1:27015` |
| Màn hình ảo | Mutter `RecordVirtual` | Driver IddCx [Virtual Display Driver](https://github.com/VirtualDrivers/Virtual-Display-Driver), `SetDisplayConfig`, `ChangeDisplaySettingsEx` |
| Lấy hình | PipeWire | DXGI Desktop Duplication |
| Nén H.264 | GStreamer `vah264enc` | Media Foundation, đổi BGRA sang NV12 bằng D3D11 |
| Chạm, cuộn | Mutter `RemoteDesktop` | `SetCursorPos`, `SendInput` |
| Giao diện | GTK 4, Adwaita | Cửa sổ và khay Win32 |
| Tự chạy | systemd | Mục "Start with Windows" |

Dùng lại được từ `ipad_monitor.py`, vì không dính tới Linux: `recv_exact`, `read_message`, `annexb`,
`touch_calls` (phép đổi tọa độ), `side_of`, `position`, `bounds`. Phải tách chúng ra trước, vì tệp này
`import gi` ở đầu nên không nạp được trên Windows. Phần còn lại phải viết mới.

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
  10 ms. Trên Windows cần bật chế độ độ trễ thấp (`CODECAPI_AVLowLatencyMode`) rồi **đo lại**.
- **Khi chậm, bỏ khung thô trước khi nén**, đừng bỏ khung đã nén: bỏ khung đã nén làm hỏng hình cho
  tới IDR kế tiếp.
- **Gửi con trỏ riêng**, đừng vẽ vào video, để chuột không phải chờ nén hình.
- **Số khung/giây thay đổi theo nội dung** (phim 24 hình/giây thì ra 24), nên không dùng nó để kết
  luận bị giật. Hãy đếm khung bị mất và nhìn độ trễ.
- Cấu hình đang chạy tốt với iPad 2360×1640: 60 Hz, VBR 18 Mbps, IDR chỉ khi được yêu cầu.

**Kết nối**

- **Kiểm tra màn hình ảo sẵn sàng rồi mới gọi iPad.** Gọi trước rồi ngắt vì lỗi sẽ làm iPad nháy
  liên tục.
- **iPad chỉ nhận một máy gửi.** Hai bản cùng chạy sẽ giành nhau mãi, nên phải chặn chạy hai bản.
- **Sau khi máy ngủ**, dịch vụ USB có thể quên iPad dù cáp còn cắm. Phải thử khóa máy, ngủ ngắn và
  ngủ dài riêng từng việc.
- Đồng hồ máy được chỉnh lại sau khi ngủ, làm số độ trễ sai trong chốc lát. Hình không bị ảnh hưởng.

**Cảm ứng và xoay**

- App iPad tự phân biệt bấm, kéo và cuộn hai ngón, nên chỉ cần đổi thành lệnh chuột.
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

## 6. Nếu tự viết, làm theo thứ tự này

1. Chạy được đoạn kiểm tra ở mục 5.
2. Gửi `welcome`, `streamConfig` và một tệp H.264 có sẵn, thấy hình trên iPad.
3. Chụp màn hình chính, nén bằng GPU, gửi trực tiếp. Đo độ trễ.
4. Cài driver màn hình ảo, chuyển sang chụp màn hình ảo.
5. Con trỏ, rồi chạm và cuộn.
6. Tự nối lại: rút cáp, khóa iPad, khóa máy, ngủ máy.
7. Xoay, nhớ vị trí, giao diện, tự chạy cùng Windows.

Giấy phép của kho này là GPL-3.0, cùng loại với OpenDisplay, nên có thể lấy mã của họ nếu giữ nguyên
ghi công và giấy phép.
