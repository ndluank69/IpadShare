using System.Xml.Linq;
using IpadMonitor;

internal static class PhoneModeTests
{
    public static void Run()
    {
        var root = XElement.Parse("<vdd_settings><global/><resolutions><resolution><width>1178</width><height>2556</height><refresh_rate>60</refresh_rate></resolution></resolutions><options/></vdd_settings>");
        if (!PhoneModes.AddMissing(root) || PhoneModes.AddMissing(root) || root.Descendants("resolution").Count() != 4 ||
            root.Element("options") == null) throw new Exception("phone modes migration");
        var source = Environment.GetEnvironmentVariable("IPADSHARE_TEST_VDD_XML");
        if (File.Exists(source))
        {
            var xml = XElement.Load(source);
            var modes = xml.Descendants("resolution").Select(r => ((int)r.Element("width")!, (int)r.Element("height")!)).ToList();
            Console.WriteLine($"VDD before: {modes.Count}, fallback: {VideoRate.NearestMode(modes,1290,2796)}, {VideoRate.NearestMode(modes,2796,1290)}");
            PhoneModes.AddMissing(xml);
            var updated = xml.Descendants("resolution").Select(r => ((int)r.Element("width")!, (int)r.Element("height")!)).ToList();
            if (modes.Except(updated).Any() || VideoRate.NearestMode(updated,1290,2796)!=(1290,2796) ||
                VideoRate.NearestMode(updated,2796,1290)!=(2796,1290)) throw new Exception("VDD migration lost modes");
            Console.WriteLine($"VDD after (in memory): {updated.Count}, both native orientations OK");
        }
    }
}
