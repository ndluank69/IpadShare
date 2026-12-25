#!/usr/bin/env python3
"""Cửa sổ xem kết nối iPad và bật/tắt dịch vụ ipad-monitor. Đóng cửa sổ không ngắt iPad."""
import json
import sys

import gi

gi.require_version("Adw", "1")
gi.require_version("Gtk", "4.0")
from gi.repository import Adw, Gdk, Gio, GLib, Gtk  # noqa: E402

from ipad_monitor import STATUS_FILE  # noqa: E402

APP_ID = "local.IpadMonitor"
SYSTEMD = "org.freedesktop.systemd1"
UNIT_PATH = "/org/freedesktop/systemd1/unit/ipad_2dmonitor_2eservice"
IPAD_LONG_SIDE = 108

CSS = """
.screen { border: 5px solid alpha(currentColor, .55); border-radius: 12px;
          background: alpha(currentColor, .06); transition: all 300ms; }
.base { background: alpha(currentColor, .55); border-radius: 2px 2px 9px 9px; }
.cable { background: alpha(currentColor, .2); min-height: 5px;
         margin-left: -15px; transition: all 300ms; }
.connected .screen { border-color: var(--success-color);
                     background: alpha(var(--success-color), .15); }
.connected .base, .connected .cable { background: var(--success-color); }
.connected .mark { color: var(--success-color); }
.waiting .cable { background: var(--warning-color); animation: pulse 1.4s ease-in-out infinite; }
.off { opacity: .55; }
@keyframes pulse { 50% { opacity: .2; } }
"""


def describe(active_state, status):
    """Đổi trạng thái dịch vụ thành (kiểu hình vẽ, tiêu đề, lời giải thích)."""
    if active_state == "failed":
        return "off", "Gặp lỗi nên đã dừng", "Gạt công tắc bên dưới để chạy lại."
    if active_state not in ("active", "activating"):
        return "off", "Đang tắt", "Gạt công tắc bên dưới để dùng iPad làm màn hình phụ."
    if active_state == "active" and status.get("state") == "connected":
        return "connected", "Đã kết nối", "iPad đang là màn hình thứ hai của laptop."
    message = status.get("message") or "đang tìm iPad"
    return "waiting", "Đang chờ iPad", message[0].upper() + message[1:] + "."


def read_status():
    try:
        with open(STATUS_FILE) as f:
            return json.load(f)
    except (OSError, ValueError):
        return {}  # dịch vụ chưa chạy lần nào


def box(css, width, height, child=None):
    return Adw.Bin(css_classes=[css], width_request=width, height_request=height,
                   halign=Gtk.Align.CENTER, valign=Gtk.Align.CENTER, child=child)


class Window(Adw.ApplicationWindow):
    def __init__(self, app):
        super().__init__(application=app, title="Màn hình iPad", default_width=440,
                         default_height=560, width_request=360, height_request=420)

        # Hình vẽ: laptop --- cáp --- iPad
        laptop = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, valign=Gtk.Align.CENTER)
        laptop.append(box("screen", 138, 92))
        laptop.append(box("base", 168, 9))
        self.mark = Gtk.Image(icon_name="object-select-symbolic", pixel_size=32,
                              css_classes=["mark"])
        self.ipad = box("screen", IPAD_LONG_SIDE, 75, self.mark)
        self.picture = Gtk.Box(halign=Gtk.Align.CENTER, height_request=130,
                               accessible_role=Gtk.AccessibleRole.PRESENTATION)
        for part in (laptop, box("cable", 75, 5), self.ipad):
            self.picture.append(part)

        self.heading = Gtk.Label(css_classes=["title-1"], wrap=True,
                                 justify=Gtk.Justification.CENTER)
        self.text = Gtk.Label(wrap=True, justify=Gtk.Justification.CENTER, max_width_chars=38)

        self.switch = Adw.SwitchRow(title="Dùng iPad làm màn hình phụ",
                                    subtitle="Tự bật mỗi khi bạn đăng nhập")
        self.switch.connect("notify::active", self.on_switch)
        control = Adw.PreferencesGroup()
        control.add(self.switch)

        self.size = Gtk.Label(css_classes=["dim-label", "numeric"])
        self.latency = Gtk.Label(css_classes=["dim-label", "numeric"])
        self.details = Adw.PreferencesGroup()
        for title, value in (("Độ phân giải", self.size), ("Độ trễ hình ảnh", self.latency)):
            row = Adw.ActionRow(title=title)
            row.add_suffix(value)
            self.details.add(row)
        displays = Adw.ActionRow(title="Vị trí và cỡ chữ trên iPad",
                                 subtitle="Mở phần Màn hình trong Settings", activatable=True)
        displays.add_suffix(Gtk.Image(icon_name="go-next-symbolic"))
        displays.connect("activated", self.open_settings)
        self.details.add(displays)

        content = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=18, margin_top=12,
                          margin_bottom=24, margin_start=18, margin_end=18)
        labels = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=6)
        labels.append(self.heading)
        labels.append(self.text)
        for part in (self.picture, labels, control, self.details):
            content.append(part)
        self.toasts = Adw.ToastOverlay(child=Gtk.ScrolledWindow(
            hscrollbar_policy=Gtk.PolicyType.NEVER, child=Adw.Clamp(child=content)))
        view = Adw.ToolbarView(content=self.toasts)
        view.add_top_bar(Adw.HeaderBar())
        self.set_content(view)

        bus = Gio.bus_get_sync(Gio.BusType.SESSION)
        # systemd chỉ báo thay đổi trạng thái khi có người đăng ký.
        bus.call(SYSTEMD, "/org/freedesktop/systemd1", SYSTEMD + ".Manager", "Subscribe",
                 None, None, Gio.DBusCallFlags.NONE, -1, None, None)
        self.unit = Gio.DBusProxy.new_sync(bus, Gio.DBusProxyFlags.NONE, None, SYSTEMD,
                                           UNIT_PATH, SYSTEMD + ".Unit", None)
        self.unit.connect("g-properties-changed", self.refresh)
        self.monitor = Gio.File.new_for_path(STATUS_FILE).monitor_file(
            Gio.FileMonitorFlags.NONE, None)
        self.monitor.connect("changed", self.refresh)
        self.refresh()

    def active_state(self):
        state = self.unit.get_cached_property("ActiveState")
        return state.unpack() if state else "inactive"

    def refresh(self, *_args):
        status = read_status()
        look, heading, text = describe(self.active_state(), status)
        self.picture.set_css_classes([look])
        self.heading.set_label(heading)
        self.text.set_label(text)
        self.switch.set_active(look != "off")
        connected = look == "connected"
        self.mark.set_visible(connected)
        self.details.set_visible(connected)
        if connected:
            width, height, latency = (status.get(k) for k in ("width", "height", "latency"))
            self.size.set_label(f"{width} × {height}")
            self.latency.set_label("đang đo…" if latency is None else f"{latency:.0f} ms")
            short = round(IPAD_LONG_SIDE * min(width, height) / max(width, height))
            self.ipad.set_size_request(*((IPAD_LONG_SIDE, short) if width >= height
                                         else (short, IPAD_LONG_SIDE)))

    def on_switch(self, switch, _property):
        running = describe(self.active_state(), {})[0] != "off"
        if switch.get_active() != running:  # người dùng gạt, không phải refresh() vừa đặt
            self.unit.call("Start" if switch.get_active() else "Stop",
                           GLib.Variant("(s)", ("replace",)), Gio.DBusCallFlags.NONE, -1,
                           None, self.on_switched)

    def on_switched(self, unit, result):
        try:
            unit.call_finish(result)
        except GLib.Error as e:
            self.toasts.add_toast(Adw.Toast(title=f"Không bật/tắt được: {e.message}"))
            self.refresh()

    def open_settings(self, _row):
        try:
            Gio.Subprocess.new(["gnome-control-center", "display"], Gio.SubprocessFlags.NONE)
        except GLib.Error as e:
            self.toasts.add_toast(Adw.Toast(title=f"Không mở được Settings: {e.message}"))


def on_activate(app):
    window = app.get_active_window()
    if not window:
        provider = Gtk.CssProvider()
        provider.load_from_string(CSS)
        Gtk.StyleContext.add_provider_for_display(
            Gdk.Display.get_default(), provider, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
        window = Window(app)
    window.present()


if __name__ == "__main__":
    app = Adw.Application(application_id=APP_ID)
    app.connect("activate", on_activate)
    sys.exit(app.run())
