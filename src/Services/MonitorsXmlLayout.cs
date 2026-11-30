using System.Globalization;
using System.Xml.Linq;
using Wallpaperer.Models;

namespace Wallpaperer.Services;

public static class MonitorsXmlLayout
{
    public static string DefaultPath()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".config", "monitors.xml");
    }

    public static IReadOnlyList<MonitorDevice> TryLoad(string? path = null)
    {
        path ??= DefaultPath();
        try
        {
            if (!File.Exists(path))
                return [];
            return Parse(File.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Xml.XmlException or InvalidOperationException)
        {
            return [];
        }
    }

    public static IReadOnlyList<MonitorDevice> Parse(string xml)
    {
        var document = XDocument.Parse(xml);
        var configuration = document.Descendants("configuration").FirstOrDefault()
            ?? throw new InvalidOperationException("monitors.xml has no configuration.");

        var devices = new List<MonitorDevice>();
        foreach (var logical in configuration.Elements("logicalmonitor"))
        {
            var monitor = logical.Element("monitor");
            var spec = monitor?.Element("monitorspec");
            var mode = monitor?.Element("mode");
            var connector = spec?.Element("connector")?.Value.Trim();
            if (string.IsNullOrWhiteSpace(connector) || mode is null)
                continue;

            var modeWidth = ReadInt(mode.Element("width"));
            var modeHeight = ReadInt(mode.Element("height"));
            if (modeWidth <= 0 || modeHeight <= 0)
                continue;

            var scale = ReadDouble(logical.Element("scale"));
            if (scale <= 0)
                scale = 1;

            var (width, height) = SpanLayout.LogicalSize(modeWidth, modeHeight, scale, ReadInt(logical.Element("transform")));
            var product = spec?.Element("product")?.Value.Trim();
            devices.Add(new MonitorDevice(
                connector,
                string.IsNullOrWhiteSpace(product) ? connector : product,
                ReadInt(logical.Element("x")),
                ReadInt(logical.Element("y")),
                width,
                height,
                scale,
                string.Equals(logical.Element("primary")?.Value.Trim(), "yes", StringComparison.OrdinalIgnoreCase),
                modeWidth,
                modeHeight));
        }

        return devices;
    }

    private static int ReadInt(XElement? element)
    {
        return element is not null
            && int.TryParse(element.Value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }

    private static double ReadDouble(XElement? element)
    {
        return element is not null
            && double.TryParse(element.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : 0;
    }
}
