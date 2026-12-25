"""Chạy: python3 test_ipad_monitor.py (không cần iPad)."""
import os
import plistlib
import socket
import struct
import tempfile
import threading

import ipad_monitor as m
import ipad_monitor_window as w


def nal(data):
    return len(data).to_bytes(4, "big") + data


# AUD (0x09) bị bỏ, các NAL khác giữ nguyên thứ tự và có mã bắt đầu 4 byte.
au = nal(b"\x09\x10") + nal(b"\x67sps") + nal(b"\x68pps") + nal(b"\x65idr")
assert m.annexb(au) == b"\0\0\0\1\x67sps\0\0\0\1\x68pps\0\0\0\1\x65idr"

a, b = socket.socketpair()
a.sendall(nal(b'{"type":"kf"}') + nal(b"not json") + nal(b"[1]") + b"\0\0\0\0")
assert m.read_message(b) == {"type": "kf"}
assert m.read_message(b) == {}
assert m.read_message(b) == {}
try:
    m.read_message(b)
    raise SystemExit("độ dài 0 phải bị từ chối")
except ConnectionError:
    pass
a.close()
try:
    m.read_message(b)
    raise SystemExit("kết nối đóng phải báo lỗi")
except ConnectionError:
    pass

# Xcursor: chọn cỡ gần nhất, BGRA nhân sẵn alpha -> RGBA thường.
def image(width, pixels):
    return struct.pack("<9I", 36, 0xFFFD0002, 0, 1, width, 1, 3, 4, 0) + pixels


small, big = image(1, b"\1\2\3\xff"), image(2, b"\x40\x20\x00\x80" + b"\0\0\0\0")
data = struct.pack("<4sIII", b"Xcur", 16, 1, 2)
data += struct.pack("<III", 0xFFFD0002, 24, 40) + struct.pack("<III", 0xFFFD0002, 48, 40 + len(small))
data += small + big
assert m.read_xcursor(data, 20) == (1, 1, 3, 4, b"\3\2\1\xff")
assert m.read_xcursor(data, 50) == (2, 1, 3, 4, b"\x00\x3f\x7f\x80" + b"\0\0\0\0")


# Chạm và cuộn: tọa độ theo điểm logic, luôn nằm trong màn hình; cuộn ngược dấu với ngón tay.
def touch(phase, x, y):
    return m.touch_calls({"type": "touch", "phase": phase, "x": x, "y": y}, 1180, 820)


move = "NotifyPointerMotionAbsolute", "(sdd)"
button = "NotifyPointerButton", "(ib)"
assert touch("began", .5, .5) == [(*move, (590, 410)), (*button, (0x110, True))]
assert touch("moved", 1.5, -1) == [(*move, (1180, 0))]
assert touch("ended", 0, 0)[1] == touch("cancelled", 0, 0)[1] == (*button, (0x110, False))
assert m.touch_calls({"type": "scroll", "dx": 3, "dy": -8}, 1, 1) == [
    ("NotifyPointerAxis", "(ddu)", (-3, 8, 4))]
assert m.panel_size({"pixelsWide": 9, "pixelsHigh": 9,
                     "panel": {"pixelsWide": 1641, "pixelsHigh": 2360}}) == (1640, 2360)


# Vị trí iPad: nhớ rồi đặt lại đúng chỗ ở cả bốn phía; xoay dọc vẫn phải chạm màn hình laptop.
laptop = (0, 0, 1920, 1200)
for x, y, side in ((-1180, 90, "left"), (1920, -50, "right"), (30, -820, "above"), (7, 1200, "below")):
    assert m.side_of(laptop, (x, y, 1180, 820))[0] == side
    assert m.position(laptop, (1180, 820), *m.side_of(laptop, (x, y, 1180, 820))) == (x, y)
assert m.position(laptop, (820, 1180), "above", -1100) == (-819, -1180)
assert m.position(laptop, (820, 1180), "left", 5000) == (-820, 1199)
assert m.bounds([{"rect": laptop}, {"rect": (-1180, 90, 1180, 1300)}]) == (-1180, 0, 3100, 1390)


# Cửa sổ: dịch vụ đã dừng thì không được tin tệp trạng thái cũ còn ghi "đã kết nối".
connected = {"state": "connected", "width": 2360, "height": 1640}
assert w.describe("active", connected)[0] == "connected"
assert w.describe("activating", connected)[0] == "waiting"
assert w.describe("inactive", connected)[0] == w.describe("failed", connected)[0] == "off"
assert w.describe("active", {"state": "waiting", "message": "cắm iPad"})[2] == "Cắm iPad."
assert w.describe("active", {})[0] == "waiting"


# usbmuxd giả: chưa cắm, chỉ có Wi-Fi, app chưa mở, rồi nối được.
def mux_server(path, replies):
    server = socket.socket(socket.AF_UNIX)
    server.bind(path)
    server.listen()

    def serve():
        for reply in replies:
            conn = server.accept()[0]
            size = struct.unpack("<I", m.recv_exact(conn, 4))[0]
            m.recv_exact(conn, size - 4)
            body = plistlib.dumps(reply)
            conn.sendall(struct.pack("<IIII", 16 + len(body), 1, 8, 1) + body)
            conns.append(conn)

    conns = []
    threading.Thread(target=serve, daemon=True).start()


def connect_error():
    try:
        m.connect_app(m.find_ipad()).close()
    except ConnectionError as e:
        return str(e)


def devices(*kinds):
    return {"DeviceList": [{"DeviceID": i, "Properties": {"ConnectionType": k}}
                           for i, k in enumerate(kinds)]}


with tempfile.TemporaryDirectory() as folder:
    m.USBMUXD = os.path.join(folder, "mux")
    assert "cáp" in connect_error()  # usbmuxd không chạy
    mux_server(m.USBMUXD, [devices(), devices("Network"), devices("USB"), {"Number": 3},
                           devices("Network", "USB"), {"Number": 0}])
    assert "cáp" in connect_error()
    assert "cáp" in connect_error()
    assert "OpenDisplay" in connect_error()
    assert connect_error() is None
print("OK")
