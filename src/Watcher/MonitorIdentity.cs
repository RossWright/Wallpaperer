using System.Text;

namespace Wallpaperer.Watcher;

public static class MonitorIdentity
{
    private static readonly byte[] Header = [0x00, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x00];

    /// <summary>Vendor, product, serial and build date from an EDID block.</summary>
    public static string? FromEdid(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 128 || !edid[..8].SequenceEqual(Header))
            return null;

        var serial = "";
        for (var offset = 54; offset <= 108; offset += 18)
        {
            var block = edid.Slice(offset, 18);
            if (block[0] == 0 && block[1] == 0 && block[3] == 0xFF)
                serial = Encoding.ASCII.GetString(block[5..]).Split('\n')[0].Trim();
        }

        return $"edid:{Convert.ToHexString(edid.Slice(8, 10))}:{serial}";
    }

    public static string? FromMutter(string? vendor, string? product, string? serial)
    {
        if (string.IsNullOrWhiteSpace(vendor) || vendor == "unknown")
            return null;
        return $"mutter:{vendor}:{product}:{serial}";
    }

    /// <summary>Mutter calls the kernel's HDMI-A-1 connector HDMI-1.</summary>
    public static string NormalizeConnector(string connector) =>
        connector.StartsWith("HDMI-A-", StringComparison.Ordinal) ? "HDMI-" + connector[7..] : connector;

    /// <summary>Reads EDIDs of connected outputs from sysfs, which the snap sandbox allows.</summary>
    public static Dictionary<string, string> ReadSysfs(string root = "/sys/class/drm")
    {
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        var clashes = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (!Directory.Exists(root))
                return found;
            foreach (var entry in Directory.EnumerateDirectories(root, "card*-*"))
            {
                var name = Path.GetFileName(entry);
                var connector = NormalizeConnector(name[(name.IndexOf('-') + 1)..]);
                try
                {
                    if (File.ReadAllText(Path.Combine(entry, "status")).Trim() != "connected")
                        continue;
                    if (FromEdid(File.ReadAllBytes(Path.Combine(entry, "edid"))) is not { } id)
                        continue;
                    if (!found.TryAdd(connector, id))
                        clashes.Add(connector);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }

        foreach (var connector in clashes)
            found.Remove(connector);
        return found;
    }
}
