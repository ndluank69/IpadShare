// GNOME 50 chỉ gửi khung hình (kèm tọa độ con trỏ) của màn hình ảo khi có gì đó được vẽ lại.
// Một điểm ảnh gần như trong suốt đi theo con trỏ trên màn hình ảo sẽ tạo ra lần vẽ lại đó.
import Clutter from 'gi://Clutter';
import Cogl from 'gi://Cogl';
import Gio from 'gi://Gio';
import * as Main from 'resource:///org/gnome/shell/ui/main.js';
import {QuickToggle, SystemIndicator} from 'resource:///org/gnome/shell/ui/quickSettings.js';
import {Extension} from 'resource:///org/gnome/shell/extensions/extension.js';

const SYSTEMD = 'org.freedesktop.systemd1';
const Unit = Gio.DBusProxy.makeProxyWrapper(`<node><interface name="${SYSTEMD}.Unit">
    <method name="Start"><arg type="s" direction="in"/><arg type="o" direction="out"/></method>
    <method name="Stop"><arg type="s" direction="in"/><arg type="o" direction="out"/></method>
    <property name="ActiveState" type="s" access="read"/>
</interface></node>`);

export default class IpadMonitorCursor extends Extension {
    enable() {
        this._dot = new Clutter.Actor({
            width: 1, height: 1, visible: false,
            background_color: new Cogl.Color({red: 0, green: 0, blue: 0, alpha: 1}),
        });
        Main.layoutManager.uiGroup.add_child(this._dot);
        this._tracker = global.backend.get_cursor_tracker();
        this._tracker.connectObject('position-invalidated', () => this._follow(), this);
        Main.layoutManager.connectObject('monitors-changed', () => this._findVirtual(), this);
        this._findVirtual();
        this._addToggle();
    }

    // Nút iPad trong Quick Settings: chạy hoặc dừng ipad-monitor.service.
    _addToggle() {
        const toggle = new QuickToggle({title: 'iPad', iconName: 'video-display-symbolic'});
        this._indicator = new SystemIndicator();
        this._indicator.quickSettingsItems.push(toggle);
        Main.panel.statusArea.quickSettings.addExternalIndicator(this._indicator);

        // systemd chỉ báo thay đổi trạng thái khi có người đăng ký.
        Gio.DBus.session.call(SYSTEMD, '/org/freedesktop/systemd1', `${SYSTEMD}.Manager`,
            'Subscribe', null, null, Gio.DBusCallFlags.NONE, -1, null, null);
        const unit = new Unit(Gio.DBus.session, SYSTEMD,
            '/org/freedesktop/systemd1/unit/ipad_2dmonitor_2eservice', () => sync());
        const sync = () => {
            if (this._unit === unit)
                toggle.checked = unit.ActiveState === 'active';
        };
        this._unit = unit;
        unit.connectObject('g-properties-changed', sync, toggle);
        toggle.connect('clicked', () => {
            const call = toggle.checked ? unit.StopAsync('replace') : unit.StartAsync('replace');
            call.catch(e => Main.notifyError('iPad', e.message));
        });
    }

    disable() {
        this._unit = null;
        this._indicator.quickSettingsItems.forEach(item => item.destroy());
        this._indicator.destroy();
        this._indicator = null;
        this._tracker.disconnectObject(this);
        Main.layoutManager.disconnectObject(this);
        this._dot.destroy();
        this._dot = this._tracker = this._virtual = null;
    }

    _findVirtual() {
        const logical = global.backend.get_monitor_manager().get_logical_monitors();
        this._virtual = logical
            .filter(l => l.get_monitors().some(m => m.get_vendor() === 'MetaVendor'))
            .map(l => Main.layoutManager.monitors[l.get_number()])
            .filter(m => m);
        this._follow();
    }

    _follow() {
        const [{x, y}] = this._tracker.get_pointer();
        const inside = this._virtual.some(m =>
            x >= m.x && x < m.x + m.width && y >= m.y && y < m.y + m.height);
        if (inside)
            this._dot.set_position(Math.floor(x), Math.floor(y));
        this._dot.visible = inside;
    }
}
