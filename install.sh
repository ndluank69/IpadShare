#!/bin/bash
# Cài hoặc cập nhật "Màn hình iPad" cho người dùng hiện tại. Chạy lại bao nhiêu lần cũng được.
set -euo pipefail
cd "$(dirname "$0")"
app="$HOME/.local/share/ipad-monitor"
extension=ipad-monitor@local

if [ "$EUID" -eq 0 ]; then
    echo "Đừng chạy bằng sudo; script sẽ tự hỏi mật khẩu khi cần." >&2
    exit 1
fi
if ! command -v apt-get >/dev/null || ! gnome-shell --version 2>/dev/null | grep -q ' 50\.'; then
    echo "Cần Ubuntu với GNOME 50 (Ubuntu 26.04)." >&2
    exit 1
fi

packages=(python3-gi gir1.2-gtk-4.0 gir1.2-adw-1 gir1.2-gst-plugins-base-1.0
          gir1.2-gdkpixbuf-2.0 gstreamer1.0-pipewire gstreamer1.0-plugins-bad
          gstreamer1.0-plugins-extra usbmuxd)
if ! dpkg -s "${packages[@]}" >/dev/null 2>&1; then
    echo "Cài các gói cần thiết (cần mật khẩu)..."
    sudo apt-get install -y "${packages[@]}"
fi
if ! gst-inspect-1.0 --exists vah264enc; then
    echo "Card đồ họa hoặc driver VA-API của máy này không nén được H.264 (thiếu vah264enc)." >&2
    exit 1
fi

if ! cmp -s usbmuxd-after-sleep.service /etc/systemd/system/usbmuxd-after-sleep.service; then
    echo "Cài phần nhận lại iPad sau khi máy ngủ (cần mật khẩu)..."
    sudo install -m 644 usbmuxd-after-sleep.service /etc/systemd/system/
    sudo systemctl enable usbmuxd-after-sleep.service
fi

install -Dm644 ipad_monitor.py ipad_monitor_window.py -t "$app"
install -Dm644 "gnome-extension/$extension"/* -t "$HOME/.local/share/gnome-shell/extensions/$extension"
install -Dm644 local.IpadMonitor.svg -t "$HOME/.local/share/icons/hicolor/scalable/apps"
install -Dm644 local.IpadMonitor.desktop -t "$HOME/.local/share/applications"
sed -i "s|@APP@|$app|" "$HOME/.local/share/applications/local.IpadMonitor.desktop"
install -Dm644 ipad-monitor.service -t "$HOME/.config/systemd/user"

# "gnome-extensions enable" từ chối tiện ích mới chép vào cho tới lần đăng nhập sau.
python3 - "$extension" <<'PY'
import sys
from gi.repository import Gio
settings = Gio.Settings.new("org.gnome.shell")
enabled = settings.get_strv("enabled-extensions")
if sys.argv[1] not in enabled:
    settings.set_strv("enabled-extensions", [*enabled, sys.argv[1]])
    Gio.Settings.sync()
PY

systemctl --user daemon-reload
systemctl --user reenable ipad-monitor.service
systemctl --user restart ipad-monitor.service

echo
echo "Xong. Đăng xuất rồi đăng nhập lại một lần để bật con trỏ mượt và nút iPad."
echo "Sau đó nhấn phím Super, gõ \"iPad\" và mở \"Màn hình iPad\"."
