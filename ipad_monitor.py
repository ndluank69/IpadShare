#!/usr/bin/env python3
"""Dùng iPad làm màn hình thứ 2 của Ubuntu (GNOME Wayland) qua cáp USB.

iPad chạy app OpenDisplay (App Store), mở sẵn ở phía trước. Chương trình chờ iPad và tự
nối lại khi rút/cắm cáp. Dừng bằng Ctrl+C.
Giao thức: https://github.com/peetzweg/opendisplay/blob/HEAD/PROTOCOL.md
"""
import argparse
import base64
import json
import os
import plistlib
import signal
import socket
import struct
import sys
import threading
import time

import gi

gi.require_version("GdkPixbuf", "2.0")
gi.require_version("Gst", "1.0")
gi.require_version("GstVideo", "1.0")
from gi.repository import GdkPixbuf, Gio, GLib, Gst, GstVideo  # noqa: E402

PORT = 9000
USBMUXD = "/run/usbmuxd"
RETRY_SECONDS = 2
VIDEO_RETRY_SECONDS = 10
FPS = 60
BITRATE_KBPS = 18000
SC = "org.gnome.Mutter.ScreenCast"
RD = "org.gnome.Mutter.RemoteDesktop"
DC = "org.gnome.Mutter.DisplayConfig"
BTN_LEFT = 0x110
AXIS_FINISH, AXIS_FINGER = 1, 4
ROTATE_SETTLE_MS = 150  # xoay iPad có thể báo vài kích thước trung gian
PLACE_FILE = os.path.join(GLib.get_user_config_dir(), "ipad-monitor.json")
STATUS_FILE = os.path.join(GLib.get_user_runtime_dir(), "ipad-monitor.json")
SCROLL_END_MS = 60  # iPad không báo lúc nhấc tay khi cuộn


# ---------- USB (usbmuxd) và khung tin ----------

def recv_exact(sock, n):
    buf = bytearray()
    while len(buf) < n:
        chunk = sock.recv(n - len(buf))
        if not chunk:
            raise ConnectionError("iPad đã đóng kết nối")
        buf += chunk
    return bytes(buf)


def usbmux(message):
    """Gửi một yêu cầu tới usbmuxd trên socket mới; trả về (socket, trả lời)."""
    sock = socket.socket(socket.AF_UNIX)
    sock.settimeout(5)
    sock.connect(USBMUXD)
    body = plistlib.dumps({"ProgName": "ipad-monitor", "ClientVersionString": "1", **message})
    sock.sendall(struct.pack("<IIII", 16 + len(body), 1, 8, 1) + body)
    size = struct.unpack("<I", recv_exact(sock, 4))[0]
    return sock, plistlib.loads(recv_exact(sock, size - 4)[12:])


def find_ipad():
    try:
        sock, reply = usbmux({"MessageType": "ListDevices"})
        sock.close()
        devices = reply["DeviceList"]
    except (FileNotFoundError, ConnectionRefusedError):
        devices = []  # Ubuntu chỉ chạy usbmuxd khi có thiết bị Apple được cắm
    usb = [d for d in devices if d["Properties"]["ConnectionType"] == "USB"]
    if not usb:
        raise ConnectionError("cắm iPad bằng cáp truyền được dữ liệu và mở khóa")
    return usb[0]["DeviceID"]


def connect_app(device):
    sock, reply = usbmux({"MessageType": "Connect", "DeviceID": device,
                          "PortNumber": socket.htons(PORT)})
    if reply["Number"] != 0:
        sock.close()
        raise ConnectionError("mở app OpenDisplay trên iPad và để ở phía trước")
    return sock


def read_message(sock):
    size = struct.unpack(">I", recv_exact(sock, 4))[0]
    if not 0 < size < 1 << 20:
        raise ConnectionError(f"iPad gửi gói tin sai độ dài: {size}")
    try:
        message = json.loads(recv_exact(sock, size))
    except ValueError:
        return {}
    return message if isinstance(message, dict) else {}


def annexb(au):
    """NAL có tiền tố độ dài 4 byte -> mã bắt đầu 4 byte mà giao thức bắt buộc; bỏ AUD."""
    out, i = bytearray(), 0
    while i < len(au):
        size = int.from_bytes(au[i:i + 4], "big")
        nal = au[i + 4:i + 4 + size]
        i += 4 + size
        if nal and nal[0] & 0x1F != 9:
            out += b"\0\0\0\1" + nal
    return bytes(out)


def now_ms():
    return time.time() * 1000


def read_xcursor(data, size):
    """Ảnh gần cỡ size nhất trong tệp Xcursor: (rộng, cao, hotspot x, hotspot y, RGBA)."""
    magic, _, _, count = struct.unpack_from("<4sIII", data)
    if magic != b"Xcur":
        raise ValueError("không phải tệp Xcursor")
    toc = [struct.unpack_from("<III", data, 16 + 12 * i) for i in range(count)]
    images = [(abs(nominal - size), at) for kind, nominal, at in toc if kind == 0xFFFD0002]
    at = min(images)[1]
    width, height, hot_x, hot_y = struct.unpack_from("<IIII", data, at + 16)
    rgba = bytearray()
    for i in range(at + 36, at + 36 + 4 * width * height, 4):
        b, g, red, a = data[i:i + 4]  # đã nhân sẵn alpha, PNG thì không
        rgba += bytes(min(255, c * 255 // a) if a else 0 for c in (red, g, b)) + bytes([a])
    return width, height, hot_x, hot_y, bytes(rgba)


def load_cursor(scale):
    settings = Gio.Settings.new("org.gnome.desktop.interface")
    size = settings.get_int("cursor-size") * scale
    for theme in (settings.get_string("cursor-theme"), "Adwaita"):
        try:
            with open(f"/usr/share/icons/{theme}/cursors/default", "rb") as f:
                return read_xcursor(f.read(), size)
        except OSError:
            continue
    sys.exit("Không tìm thấy ảnh con trỏ trong /usr/share/icons.")


# ---------- Phiên làm việc ----------

def panel_size(hello):
    panel = hello.get("panel") or hello
    # H.264 4:2:0 cần kích thước chẵn.
    return tuple(int(panel[k]) & ~1 for k in ("pixelsWide", "pixelsHigh"))


def touch_calls(message, width, height):
    """Đổi một tin chạm/cuộn của iPad thành các lệnh chuột (tên, kiểu, tham số) của GNOME.

    width, height: kích thước màn hình ảo theo điểm logic (đã chia tỉ lệ).
    """
    if message["type"] == "scroll":  # cuộn tự nhiên: nội dung đi theo ngón tay
        return [("NotifyPointerAxis", "(ddu)", (-message["dx"], -message["dy"], AXIS_FINGER))]
    x, y = (min(max(message[k], 0), 1) for k in "xy")
    calls = [("NotifyPointerMotionAbsolute", "(sdd)", (x * width, y * height))]
    if message["phase"] != "moved":
        calls.append(("NotifyPointerButton", "(ib)", (BTN_LEFT, message["phase"] == "began")))
    return calls


# ---------- vị trí iPad cạnh các màn hình khác ----------

def side_of(others, ipad):
    """iPad nằm phía nào của khung bao các màn hình khác, và lệch bao nhiêu dọc theo cạnh đó."""
    x, y, width, height = others
    if ipad[0] + ipad[2] <= x:
        return "left", ipad[1] - y
    if ipad[1] + ipad[3] <= y:
        return "above", ipad[0] - x
    if ipad[1] >= y + height:
        return "below", ipad[0] - x
    return "right", ipad[1] - y


def position(others, size, side, offset):
    x, y, width, height = others
    beside = side in ("left", "right")
    # GNOME bắt các màn hình phải chạm nhau; xoay iPad có thể làm độ lệch cũ quá lớn.
    offset = min(max(offset, 1 - size[beside]), (height if beside else width) - 1)
    return {"left": (x - size[0], y + offset), "right": (x + width, y + offset),
            "above": (x + offset, y - size[1]), "below": (x + offset, y + height)}[side]


def bounds(items):
    left, top = (min(i["rect"][k] for i in items) for k in (0, 1))
    right, bottom = (max(i["rect"][k] + i["rect"][k + 2] for i in items) for k in (0, 1))
    return left, top, right - left, bottom - top


def load_place():
    try:
        with open(PLACE_FILE) as f:
            place = json.load(f)
        return place["side"], place["offset"], place["scale"]
    except (OSError, ValueError, KeyError, TypeError):
        return "right", 0, 2


def write_status(**status):
    """Báo trạng thái cho cửa sổ ipad_monitor_window.py; đổi tên để nó không đọc phải tệp dở."""
    with open(STATUS_FILE + ".new", "w") as f:
        json.dump(status, f)
    os.replace(STATUS_FILE + ".new", STATUS_FILE)


class Session:
    def __init__(self, scale):
        self.side, self.offset, saved_scale = load_place()
        self.scale = scale or saved_scale
        self.known = None  # các màn hình đang cắm, lần cuối xếp chỗ cho iPad
        self.loop = GLib.MainLoop()
        self.send_lock = threading.Lock()
        self.pipeline = None
        self.captured = self.sent = 0  # số khung từ lần báo cáo trước
        self.error = None
        self.video_failed = False
        self.scrolls = 0
        self.remote = None
        self.subscriptions = []
        self.sock = None
        self.bus = Gio.bus_get_sync(Gio.BusType.SESSION)
        device = find_ipad()
        # Hỏi GNOME trước khi gọi iPad: đang khóa máy thì bị từ chối, và nối rồi ngắt
        # liên tục sẽ làm iPad nháy.
        self.create_session()
        try:
            self.sock = connect_app(device)
            hello = read_message(self.sock)
        except OSError as e:
            opened = self.sock is not None
            self.close()
            if opened:
                raise ConnectionError(
                    "mở khóa iPad và để app OpenDisplay ở phía trước") from None
            raise e
        if hello.get("type") != "hello":
            sys.exit("App trên iPad trả lời không đúng giao thức OpenDisplay.")
        self.width, self.height = self.panel = panel_size(hello)

    def run(self):
        """Chạy tới khi mất kết nối, dọn sạch rồi báo lý do bằng ConnectionError."""
        print(f"Đã nối iPad qua USB: {self.width}x{self.height}.")
        self.welcome()
        threading.Thread(target=self.read_loop, daemon=True).start()
        ping = GLib.timeout_add_seconds(2, self.ping)
        try:
            self.create_monitor()
            self.loop.run()
        finally:
            GLib.source_remove(ping)
            self.close()
        raise ConnectionError(self.error)

    def close(self):
        # Ngắt socket trước để luồng video đang gửi dở không giữ pipeline lại.
        if self.sock:
            try:
                self.sock.shutdown(socket.SHUT_RDWR)
            except OSError:
                pass  # iPad đã ngắt trước
        self.close_monitor()
        if self.sock:
            self.sock.close()

    def stop_video(self):
        if self.pipeline:
            self.pipeline.get_bus().remove_signal_watch()
            self.pipeline.set_state(Gst.State.NULL)
            self.pipeline = None  # cắt vòng tham chiếu, nếu không mỗi lần nối lại rò 3 tệp mở

    def close_monitor(self):
        self.stop_video()
        while self.subscriptions:
            self.bus.signal_unsubscribe(self.subscriptions.pop())
        if self.remote:
            try:
                self.call(RD, self.remote, RD + ".Session", "Stop")
            except GLib.Error:
                pass  # GNOME đã tự đóng phiên
            self.remote = None

    def stop(self, error):
        self.error = self.error or error
        self.loop.quit()
        return GLib.SOURCE_REMOVE

    # --- gửi / nhận ---

    def send(self, payload):
        try:
            with self.send_lock:
                self.sock.sendall(struct.pack(">I", len(payload)) + payload)
            return True
        except OSError as e:
            GLib.idle_add(self.stop, f"mất kết nối iPad ({e})")
            return False

    def send_json(self, **message):
        return self.send(json.dumps(message, separators=(",", ":")).encode())

    def welcome(self):
        self.send_json(type="welcome", pv=3, min=1)

    def send_cursor_image(self):
        # shortcut: luôn là mũi tên, vì pipewiresrc chỉ cho tọa độ chứ không cho hình con trỏ;
        # cần đổi hình (chữ I, bàn tay) thì phải đọc PipeWire trực tiếp
        width, height, hot_x, hot_y, rgba = load_cursor(self.scale)
        pixbuf = GdkPixbuf.Pixbuf.new_from_bytes(
            GLib.Bytes.new(rgba), GdkPixbuf.Colorspace.RGB, True, 8, width, height, width * 4)
        png = pixbuf.save_to_bufferv("png", [], [])[1]
        self.send_json(type="cursorImg", nw=width / self.width, nh=height / self.height,
                       ax=hot_x / width, ay=hot_y / height, png=base64.b64encode(png).decode())

    def on_captured(self, _pad, info):
        """Tọa độ con trỏ đi kèm mỗi khung chụp; gửi riêng nên không chờ nén video."""
        self.captured += 1
        meta = GstVideo.buffer_get_video_region_of_interest_meta_id(info.get_buffer(), 0)
        # Đầu mũi tên đã sang laptop thì ẩn, dù hình còn ló qua mép. Tọa độ âm tới đây
        # dưới dạng số không dấu rất lớn nên cũng bị loại.
        inside = meta and meta.x < self.width and meta.y < self.height
        cursor = (meta.x, meta.y) if inside else None
        if cursor != self.cursor:
            self.cursor = cursor
            if cursor:
                self.send_json(type="cursor", v=1, x=cursor[0] / self.width,
                               y=cursor[1] / self.height)
            else:
                self.send_json(type="cursor", v=0)
        return Gst.PadProbeReturn.OK

    def ping(self):
        self.send_json(type="ping")
        return GLib.SOURCE_CONTINUE

    def read_loop(self):
        try:
            while True:
                message = read_message(self.sock)
                kind = message.get("type")
                if kind == "ping":
                    self.send_json(type="pong", t=message.get("t"), mt=now_ms())
                elif kind == "kf":
                    self.force_keyframe()
                elif kind == "hello":
                    self.welcome()
                    self.panel = panel_size(message)
                    GLib.timeout_add(ROTATE_SETTLE_MS, self.rotate)
                elif kind in ("touch", "scroll"):
                    self.on_touch(message)
                elif kind == "stats":
                    # fps là số lần hình đổi (phim 24 fps thì ra 24), nên chỉ "bỏ" mới là mất khung.
                    captured, sent = self.captured, self.sent
                    self.captured = self.sent = 0
                    GLib.idle_add(self.report, message.get("e2e50"))
                    if sys.stdout.isatty():  # chạy nền thì không ghi đầy nhật ký
                        print(f"Hình đổi {message.get('fps')} lần/giây | "
                              f"bỏ {max(0, captured - sent - 1)} khung | "
                              f"trễ {message.get('e2e50')} ms, tệ nhất {message.get('e2e95')} ms | "
                              f"{message.get('mbps')} Mbps")
                elif kind in ("sleeping", "closing"):
                    raise ConnectionError("iPad đã khóa hoặc đóng app")
        except OSError as e:
            GLib.idle_add(self.stop, str(e))

    def report(self, latency=None):
        if self.loop.is_running():  # tin đến muộn của phiên đã đóng thì bỏ
            write_status(state="connected", width=self.width, height=self.height,
                         latency=latency)
        return GLib.SOURCE_REMOVE

    # --- chạm và cuộn ---

    def on_touch(self, message):
        remote, stream = self.remote, self.stream  # luồng chính có thể đang dựng lại màn hình
        if not remote or not stream:
            return
        if message["type"] == "scroll":
            message = message | {k: message[k] / self.scale for k in ("dx", "dy")}
            self.scrolls += 1
            GLib.timeout_add(SCROLL_END_MS, self.end_scroll, remote, self.scrolls)
        for method, kind, args in touch_calls(
                message, self.width / self.scale, self.height / self.scale):
            if "s" in kind:
                args = (stream, *args)
            self.notify(remote, method, GLib.Variant(kind, args))

    def end_scroll(self, remote, count):
        """Hết tin cuộn là đã nhấc tay: báo GNOME để ứng dụng trôi theo quán tính."""
        if count == self.scrolls:
            self.notify(remote, "NotifyPointerAxis",
                        GLib.Variant("(ddu)", (0, 0, AXIS_FINGER | AXIS_FINISH)))
        return GLib.SOURCE_REMOVE

    def notify(self, remote, method, args):
        # Không chờ trả lời nên không làm chậm luồng đọc; D-Bus vẫn giữ đúng thứ tự.
        self.bus.call(RD, remote, RD + ".Session", method, args, None,
                      Gio.DBusCallFlags.NONE, -1, None, None)

    # --- màn hình ảo ---

    def call(self, name, path, interface, method, args=None):
        return self.bus.call_sync(name, path, interface, method, args, None,
                                  Gio.DBusCallFlags.NONE, 5000, None).unpack()

    def create_session(self):
        """Phiên hình gắn vào phiên điều khiển: iPad bấm được, và hai phiên đóng cùng nhau."""
        self.stream = None
        try:
            self.remote = self.call(RD, "/org/gnome/Mutter/RemoteDesktop", RD, "CreateSession")[0]
            session_id = self.call(RD, self.remote, "org.freedesktop.DBus.Properties", "Get",
                                   GLib.Variant("(ss)", (RD + ".Session", "SessionId")))[0]
            self.screencast = self.call(
                SC, "/org/gnome/Mutter/ScreenCast", SC, "CreateSession",
                GLib.Variant("(a{sv})", ({
                    "remote-desktop-session-id": GLib.Variant("s", session_id)},)))[0]
        except GLib.Error as e:
            self.close_monitor()
            if "inhibited" in e.message:
                raise ConnectionError(
                    "GNOME đang chặn chia sẻ màn hình vì máy khóa. Nếu đã mở khóa mà vẫn "
                    "bị chặn, hãy đăng xuất rồi đăng nhập lại") from None
            raise

    def rotate(self):
        """Đổi chế độ ngang/dọc của cùng một màn hình ảo, nên cửa sổ trên iPad vẫn ở lại."""
        # shortcut: iPad chia đôi màn hình thì hình chỉ thu nhỏ lại có viền đen; muốn vừa khít
        # phải tạo lại màn hình ảo, và cửa sổ sẽ bị đẩy về laptop
        if self.loop.is_running() and self.pipeline and self.panel == (self.height, self.width):
            self.stop_video()
            self.width, self.height = self.panel
            try:
                self.arrange(*self.read_layout())
            except GLib.Error as e:
                self.stop(f"không xoay được màn hình ({e.message})")
                return GLib.SOURCE_REMOVE
            self.announce()
            self.start_video(self.node)
        return GLib.SOURCE_REMOVE

    def read_layout(self):
        """(số phiên bản, tên các màn hình, bố cục hiện tại, bố cục của iPad)."""
        serial, monitors, logical = self.call(
            DC, "/org/gnome/Mutter/DisplayConfig", DC, "GetCurrentState")[:3]
        modes = {monitor[0]: monitor[1] for monitor in monitors}
        others, ipad = [], None
        for x, y, scale, transform, primary, ids, _props in logical:
            current = [next(m for m in modes[i] if m[6].get("is-current")) for i in ids]
            size = [round(n / scale) for n in current[0][1:3]]
            if transform % 2:
                size.reverse()
            item = {"rect": (x, y, *size), "scale": scale, "transform": transform,
                    "primary": primary,
                    "monitors": [(i[0], m[0], {}) for i, m in zip(ids, current)]}
            if ids[0][2] == "Virtual remote monitor":
                ipad = item | {"modes": {m[1:3]: m[0] for m in modes[ids[0]]}}
            else:
                others.append(item)
        return serial, sorted(modes), others, ipad

    def arrange(self, serial, _names, others, ipad):
        """Đặt iPad vào chỗ đã nhớ, đúng chiều và tỉ lệ hiện tại."""
        size = round(self.width / self.scale), round(self.height / self.scale)
        x, y = position(bounds(others), size, self.side, self.offset)
        ipad = ipad | {"rect": (x, y, *size), "scale": self.scale, "monitors": [
            (ipad["monitors"][0][0], ipad["modes"][self.width, self.height], {})]}
        items = [*others, ipad]
        left, top = bounds(items)[:2]
        layout = [(i["rect"][0] - left, i["rect"][1] - top, i["scale"], i["transform"],
                   i["primary"], i["monitors"]) for i in items]
        self.call(DC, "/org/gnome/Mutter/DisplayConfig", DC, "ApplyMonitorsConfig",
                  GLib.Variant("(uua(iiduba(ssa{sv}))a{sv})",
                               (serial, 1, layout, {})))  # 1: áp dụng ngay, không hỏi lại

    def on_layout(self, *_args):
        """Vừa có màn hình cắm/rút thì xếp lại iPad; còn lại là người dùng đổi trong Settings."""
        serial, names, others, ipad = self.read_layout()
        if not ipad or not others:
            return
        if names != self.known:
            self.known = names
            try:
                self.arrange(serial, names, others, ipad)
            except GLib.Error as e:
                print(f"GNOME không nhận vị trí đã nhớ của iPad: {e.message}")
            return
        place = *side_of(bounds(others), ipad["rect"]), ipad["scale"]
        if place != (self.side, self.offset, self.scale):
            self.side, self.offset, self.scale = place
            self.send_cursor_image()
            with open(PLACE_FILE, "w") as f:
                json.dump({"side": self.side, "offset": self.offset, "scale": self.scale}, f)

    def announce(self):
        self.cursor = ()  # chưa rõ: khung đầu tiên luôn báo iPad hiện hay ẩn con trỏ
        self.send_json(type="streamConfig", codec="h264", width=self.width,
                       height=self.height, framesPerSecond=FPS)
        self.send_cursor_image()

    def create_monitor(self):
        self.announce()
        modes = [{"size": GLib.Variant("(uu)", size),
                  "refresh-rate": GLib.Variant("d", FPS),
                  "preferred-scale": GLib.Variant("d", self.scale),
                  "is-preferred": GLib.Variant("b", size == self.panel)}
                 for size in (self.panel, self.panel[::-1])]
        props = {"cursor-mode": GLib.Variant("u", 2),  # tọa độ gửi kèm; GNOME 50 không vẽ con trỏ vào hình
                 "is-platform": GLib.Variant("b", True),  # màn hình thật, không phải "đang chia sẻ"
                 "modes": GLib.Variant("aa{sv}", modes)}
        self.stream = self.call(SC, self.screencast, SC + ".Session", "RecordVirtual",
                           GLib.Variant("(a{sv})", (props,)))[0]
        for path, owner, interface, name, handler in (
                (self.stream, SC, ".Stream", "PipeWireStreamAdded",
                 lambda *a: self.start_video(a[5].unpack()[0])),
                (self.remote, RD, ".Session", "Closed",
                 lambda *a: self.stop("GNOME đã đóng màn hình ảo")),
                (None, DC, "", "MonitorsChanged", self.on_layout)):
            self.subscriptions.append(self.bus.signal_subscribe(
                owner, owner + interface, name, path, None, Gio.DBusSignalFlags.NONE, handler))
        self.call(RD, self.remote, RD + ".Session", "Start")

    # --- video ---

    def start_video(self, node):
        self.node = node
        # vah264enc giữ lại 2 khung (33 ms) nếu nguồn không "live", mà pipewiresrc luôn khai
        # là không. Cầu nối appsink -> appsrc is-live bỏ được độ trễ đó, không sao chép hình.
        # Gửi chậm thì appsrc bỏ khung thô cũ, nên độ trễ không dồn lại.
        self.pipeline = Gst.parse_launch(
            f"pipewiresrc name=screen path={node} do-timestamp=true keepalive-time=250 "
            f"! capsfilter caps=video/x-raw(ANY),width={self.width},height={self.height} "
            "! appsink name=capture sync=false async=false max-buffers=1 emit-signals=true "
            "appsrc name=live is-live=true format=time max-buffers=1 leaky-type=downstream "
            "! vapostproc name=convert ! video/x-raw(memory:VAMemory),format=NV12 "
            f"! vah264enc name=enc b-frames=0 ref-frames=1 key-int-max=1024 "
            f"rate-control=vbr bitrate={BITRATE_KBPS} "
            "! video/x-h264,profile=high ! h264parse config-interval=-1 "
            "! video/x-h264,stream-format=avc3,alignment=au "
            "! appsink name=sink sync=false async=false max-buffers=1 emit-signals=true")
        live = self.pipeline.get_by_name("live")
        capture = self.pipeline.get_by_name("capture")
        # Chỉ nhận định dạng GPU đọc được, vì cầu nối không tự thương lượng giúp.
        capture.set_property(
            "caps", self.pipeline.get_by_name("convert").get_static_pad("sink").query_caps(None))
        capture.connect(
            "new-sample", lambda sink: live.emit("push-sample", sink.emit("pull-sample")))
        self.pipeline.get_by_name("screen").get_static_pad("src").add_probe(
            Gst.PadProbeType.BUFFER, self.on_captured)
        self.pipeline.get_by_name("sink").connect("new-sample", self.on_sample)
        bus = self.pipeline.get_bus()
        bus.add_signal_watch()
        bus.connect("message::error", self.on_video_error)
        self.pipeline.set_state(Gst.State.PLAYING)
        self.report()

    def on_video_error(self, _bus, message):
        self.video_failed = True
        self.stop(f"lỗi video: {message.parse_error()}")

    def on_sample(self, sink):
        sample = sink.emit("pull-sample")
        buf = sample.get_buffer()
        # Bộ nén dời PTS đi 1000 giờ; segment quy về đúng thời gian chạy.
        captured = sample.get_segment().to_running_time(Gst.Format.TIME, buf.pts)
        # Khung đầu tới trước khi có base_time nên ra số âm vô nghĩa.
        age_ms = max(0, sink.get_clock().get_time() - sink.get_base_time() - captured) / 1e6
        now = now_ms()
        prefix = json.dumps({"cap": now - age_ms, "snd": now}).encode()
        ok = self.send(prefix + annexb(buf.extract_dup(0, buf.get_size())))
        self.sent += ok
        return Gst.FlowReturn.OK if ok else Gst.FlowReturn.EOS

    def force_keyframe(self):
        pipeline = self.pipeline  # luồng chính có thể đóng phiên giữa chừng
        if pipeline:
            pipeline.get_by_name("enc").get_static_pad("src").send_event(
                GstVideo.video_event_new_upstream_force_key_unit(Gst.CLOCK_TIME_NONE, True, 0))


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--scale", type=float,
                        help="tỉ lệ hiển thị trên iPad (mặc định: tỉ lệ đã chọn trong Settings, "
                             "lần đầu là 2 = 200%%)")
    args = parser.parse_args()
    # Bị dừng lúc nào cũng được: tiến trình mất thì GNOME tự gỡ màn hình ảo.
    signal.signal(signal.SIGINT, signal.SIG_DFL)
    # Hai bản cùng chạy sẽ giành iPad của nhau mãi; socket trừu tượng tự nhả khi thoát.
    lock = socket.socket(socket.AF_UNIX)
    try:
        lock.bind("\0ipad-monitor")
    except OSError:
        sys.exit("Chương trình đang chạy rồi (có thể chạy nền). "
                 "Dừng bản chạy nền: systemctl --user stop ipad-monitor")
    Gst.init(None)
    shown = None
    write_status(state="waiting", message="đang tìm iPad")
    while True:
        session = None
        try:
            session = Session(args.scale)
            shown = None
            session.run()
        except (OSError, GLib.Error) as e:
            if str(e) != shown:
                shown = str(e)
                print(f"Đang chờ iPad: {shown}")
                write_status(state="waiting", message=shown)
        # Lỗi video dễ lặp lại; chờ lâu hơn để không tạo/gỡ màn hình liên tục.
        failed = session and session.video_failed
        time.sleep(VIDEO_RETRY_SECONDS if failed else RETRY_SECONDS)


if __name__ == "__main__":
    main()
