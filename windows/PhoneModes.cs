using System.Xml.Linq;

namespace IpadMonitor;

internal static class PhoneModes
{
    internal static readonly (int Width, int Height)[] Panels = [(2556,1178), (2796,1290)];

    internal static bool AddMissing(XElement root)
    {
        if (root.Name != "vdd_settings" || root.Element("resolutions") is not { } list ||
            root.Element("global")?.HasElements == true || !list.Elements("resolution").Any())
            throw new InvalidOperationException("Cấu hình driver không đúng định dạng dự kiến. Giữ nguyên file.");
        bool changed = false;
        foreach (var (x,y) in Panels)
        foreach (var (w,h) in new[] { (x,y), (y,x) })
        {
            if (list.Elements("resolution").Any(r => (int?)r.Element("width") == w && (int?)r.Element("height") == h))
                continue;
            list.Add(new XElement("resolution", new XElement("width",w), new XElement("height",h),
                new XElement("refresh_rate",60)));
            changed = true;
        }
        if (changed && list.Elements("resolution").Sum(r => Math.Max(1,r.Elements("refresh_rate").Count())) > 80)
            throw new InvalidOperationException("Quá nhiều chế độ màn hình. Giữ nguyên cấu hình driver.");
        return changed;
    }
}
