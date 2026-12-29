using SkiaSharp;
using Tmds.DBus.Protocol;

namespace Wallpaperer.Watcher;

/// <summary>
/// A StatusNotifierItem with a fixed dbusmenu. The object paths are ones the snap sandbox allows,
/// which Avalonia's generated menu path is not.
/// </summary>
internal sealed class LinuxTray : IDisposable
{
    private const string ItemInterface = "org.kde.StatusNotifierItem";
    private const string MenuInterface = "com.canonical.dbusmenu";
    private const string Properties = "org.freedesktop.DBus.Properties";
    private const string WatcherName = "org.kde.StatusNotifierWatcher";
    internal const string ItemPath = "/StatusNotifierItem";
    internal const string MenuPath = "/MenuBar";

    private const string ItemXml = """
        <node><interface name="org.kde.StatusNotifierItem">
        <property name="Category" type="s" access="read"/><property name="Id" type="s" access="read"/>
        <property name="Title" type="s" access="read"/><property name="Status" type="s" access="read"/>
        <property name="WindowId" type="i" access="read"/><property name="IconName" type="s" access="read"/>
        <property name="IconPixmap" type="a(iiay)" access="read"/><property name="Menu" type="o" access="read"/>
        <property name="ItemIsMenu" type="b" access="read"/>
        </interface></node>
        """;

    private const string MenuXml = """
        <node><interface name="com.canonical.dbusmenu">
        <property name="Version" type="u" access="read"/><property name="Status" type="s" access="read"/>
        <property name="TextDirection" type="s" access="read"/>
        <method name="GetLayout"><arg type="i" direction="in"/><arg type="i" direction="in"/><arg type="as" direction="in"/><arg type="u" direction="out"/><arg type="(ia{sv}av)" direction="out"/></method>
        <method name="GetGroupProperties"><arg type="ai" direction="in"/><arg type="as" direction="in"/><arg type="a(ia{sv})" direction="out"/></method>
        <method name="GetProperty"><arg type="i" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="out"/></method>
        <method name="Event"><arg type="i" direction="in"/><arg type="s" direction="in"/><arg type="v" direction="in"/><arg type="u" direction="in"/></method>
        <method name="EventGroup"><arg type="a(isvu)" direction="in"/><arg type="ai" direction="out"/></method>
        <method name="AboutToShow"><arg type="i" direction="in"/><arg type="b" direction="out"/></method>
        <method name="AboutToShowGroup"><arg type="ai" direction="in"/><arg type="ai" direction="out"/><arg type="ai" direction="out"/></method>
        </interface></node>
        """;

    private static readonly string[] ItemProperties =
        ["Category", "Id", "Title", "Status", "WindowId", "IconName", "IconPixmap", "Menu", "ItemIsMenu"];
    private static readonly string[] MenuProperties = ["Version", "Status", "TextDirection"];

    private readonly DBusConnection _bus;
    private readonly IReadOnlyList<TrayItem> _items;
    private readonly CancellationTokenSource _stop = new();
    private readonly (int Size, byte[] Argb) _icon = LoadIcon();

    public LinuxTray(string address, IReadOnlyList<TrayItem> items)
    {
        _bus = new DBusConnection(address);
        _items = items;
    }

    public async Task ShowAsync()
    {
        await _bus.ConnectAsync();
        _bus.AddMethodHandler(new Handler(ItemPath, HandleItem));
        _bus.AddMethodHandler(new Handler(MenuPath, HandleMenu));
        var name = $"org.kde.StatusNotifierItem-{Environment.ProcessId}-1";
        await _bus.RequestNameAsync(name);
        _ = Task.Run(() => KeepRegisteredAsync(name));
    }

    // The tray host may start late and goes away while GNOME is locked.
    private async Task KeepRegisteredAsync(string name)
    {
        try
        {
            using var owner = await _bus.WatchNameOwnerAsync(WatcherName);
            while (!_stop.IsCancellationRequested)
            {
                var current = await owner.WaitForOwnerAsync(_stop.Token);
                var gone = owner.GetOwnerChangedCancellationToken(current);
                try
                {
                    await _bus.CallMethodAsync(Register(name));
                }
                catch (Exception exception)
                {
                    Console.Error.WriteLine("Wallpaperer tray: " + exception.Message);
                }

                await Task.Delay(Timeout.Infinite, gone).ContinueWith(_ => { }, TaskScheduler.Default)
                    .WaitAsync(_stop.Token);
            }
        }
        catch (Exception)
        {
        }
    }

    private MessageBuffer Register(string name)
    {
        using var writer = _bus.GetMessageWriter();
        writer.WriteMethodCallHeader(WatcherName, "/StatusNotifierWatcher", WatcherName, "RegisterStatusNotifierItem", "s");
        writer.WriteString(name);
        return writer.CreateMessage();
    }

    private sealed class Handler(string path, Action<MethodContext> handle) : IPathMethodHandler
    {
        public string Path => path;
        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync(MethodContext context)
        {
            handle(context);
            return default;
        }
    }

    private static bool Common(MethodContext context, string xml, string[] properties, PropertyWriter write)
    {
        var request = context.Request;
        if (context.IsDBusIntrospectRequest)
        {
            using var writer = context.CreateReplyWriter("s");
            writer.WriteString(xml);
            context.Reply(writer.CreateMessage());
            return true;
        }

        if (request.InterfaceAsString != Properties)
            return false;

        var reader = request.GetBodyReader();
        reader.ReadString();
        switch (request.MemberAsString)
        {
            case "Get":
            {
                var property = reader.ReadString();
                if (!properties.Contains(property))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.UnknownProperty", property);
                    return true;
                }

                var writer = context.CreateReplyWriter("v");
                write(ref writer, property);
                context.Reply(writer.CreateMessage());
                writer.Dispose();
                return true;
            }
            case "GetAll":
            {
                var writer = context.CreateReplyWriter("a{sv}");
                var start = writer.WriteDictionaryStart();
                foreach (var property in properties)
                {
                    writer.WriteDictionaryEntryStart();
                    writer.WriteString(property);
                    write(ref writer, property);
                }

                writer.WriteDictionaryEnd(start);
                context.Reply(writer.CreateMessage());
                writer.Dispose();
                return true;
            }
            default:
                context.ReplyUnknownMethodError();
                return true;
        }
    }

    private delegate void PropertyWriter(ref MessageWriter writer, string property);

    private void HandleItem(MethodContext context)
    {
        if (!Common(context, ItemXml, ItemProperties, WriteItemProperty))
            context.ReplyUnknownMethodError();
    }

    private void WriteItemProperty(ref MessageWriter writer, string property)
    {
        switch (property)
        {
            case "Category": writer.WriteVariantString("ApplicationStatus"); break;
            case "Id": writer.WriteVariantString("wallpaperer"); break;
            case "Title": writer.WriteVariantString("Wallpaperer"); break;
            case "Status": writer.WriteVariantString("Active"); break;
            case "WindowId": writer.WriteVariantInt32(0); break;
            case "IconName": writer.WriteVariantString(""); break;
            case "Menu": writer.WriteVariantObjectPath(MenuPath); break;
            case "ItemIsMenu": writer.WriteVariantBool(true); break;
            case "IconPixmap":
                writer.WriteSignature("a(iiay)");
                var start = writer.WriteArrayStart(DBusType.Struct);
                if (_icon.Size > 0)
                {
                    writer.WriteStructureStart();
                    writer.WriteInt32(_icon.Size);
                    writer.WriteInt32(_icon.Size);
                    writer.WriteArray(_icon.Argb);
                }

                writer.WriteArrayEnd(start);
                break;
        }
    }

    private static void WriteMenuProperty(ref MessageWriter writer, string property)
    {
        switch (property)
        {
            case "Version": writer.WriteVariantUInt32(3); break;
            case "Status": writer.WriteVariantString("normal"); break;
            default: writer.WriteVariantString("ltr"); break;
        }
    }

    private Dictionary<string, VariantValue> ItemMenuProperties(int id) => id == 0
        ? new() { ["children-display"] = "submenu" }
        : new() { ["label"] = _items[id - 1].Label, ["enabled"] = true, ["visible"] = true };

    private bool Valid(int id) => id >= 0 && id <= _items.Count;

    private void WriteNode(ref MessageWriter writer, int id)
    {
        writer.WriteStructureStart();
        writer.WriteInt32(id);
        writer.WriteDictionary(ItemMenuProperties(id));
        var children = writer.WriteArrayStart(DBusType.Variant);
        if (id == 0)
        {
            for (var child = 1; child <= _items.Count; child++)
            {
                writer.WriteSignature("(ia{sv}av)");
                WriteNode(ref writer, child);
            }
        }

        writer.WriteArrayEnd(children);
    }

    private void HandleMenu(MethodContext context)
    {
        if (Common(context, MenuXml, MenuProperties, WriteMenuProperty))
            return;

        var request = context.Request;
        var reader = request.GetBodyReader();
        switch (request.InterfaceAsString == MenuInterface ? request.MemberAsString : null)
        {
            case "GetLayout":
            {
                var id = reader.ReadInt32();
                if (!Valid(id))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", "Unknown menu item");
                    return;
                }

                var writer = context.CreateReplyWriter("u(ia{sv}av)");
                writer.WriteUInt32(1);
                WriteNode(ref writer, id);
                context.Reply(writer.CreateMessage());
                writer.Dispose();
                return;
            }
            case "GetGroupProperties":
            {
                var ids = reader.ReadArrayOfInt32();
                if (ids.Length == 0)
                    ids = Enumerable.Range(0, _items.Count + 1).ToArray();
                using var writer = context.CreateReplyWriter("a(ia{sv})");
                var start = writer.WriteArrayStart(DBusType.Struct);
                foreach (var id in ids.Where(Valid))
                {
                    writer.WriteStructureStart();
                    writer.WriteInt32(id);
                    writer.WriteDictionary(ItemMenuProperties(id));
                }

                writer.WriteArrayEnd(start);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "GetProperty":
            {
                var id = reader.ReadInt32();
                var property = reader.ReadString();
                if (!Valid(id) || !ItemMenuProperties(id).TryGetValue(property, out var value))
                {
                    context.ReplyError("org.freedesktop.DBus.Error.InvalidArgs", "Unknown property");
                    return;
                }

                using var writer = context.CreateReplyWriter("v");
                writer.WriteVariant(value);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "Event":
            {
                var id = reader.ReadInt32();
                var kind = reader.ReadString();
                ReplyEmpty(context);
                Click(id, kind);
                return;
            }
            case "EventGroup":
            {
                var events = new List<(int, string)>();
                var end = reader.ReadArrayStart(DBusType.Struct);
                while (reader.HasNext(end))
                {
                    reader.AlignStruct();
                    var id = reader.ReadInt32();
                    var kind = reader.ReadString();
                    reader.ReadVariantValue();
                    reader.ReadUInt32();
                    events.Add((id, kind));
                }

                using var writer = context.CreateReplyWriter("ai");
                writer.WriteArray(Array.Empty<int>());
                context.Reply(writer.CreateMessage());
                foreach (var (id, kind) in events)
                    Click(id, kind);
                return;
            }
            case "AboutToShow":
            {
                using var writer = context.CreateReplyWriter("b");
                writer.WriteBool(false);
                context.Reply(writer.CreateMessage());
                return;
            }
            case "AboutToShowGroup":
            {
                using var writer = context.CreateReplyWriter("aiai");
                writer.WriteArray(Array.Empty<int>());
                writer.WriteArray(Array.Empty<int>());
                context.Reply(writer.CreateMessage());
                return;
            }
            default:
                context.ReplyUnknownMethodError();
                return;
        }
    }

    private static void ReplyEmpty(MethodContext context)
    {
        using var writer = context.CreateReplyWriter(null);
        context.Reply(writer.CreateMessage());
    }

    private void Click(int id, string kind)
    {
        if (kind == "clicked" && id >= 1 && id <= _items.Count)
            _ = Task.Run(_items[id - 1].Run);
    }

    private static (int, byte[]) LoadIcon()
    {
        using var stream = typeof(LinuxTray).Assembly.GetManifestResourceStream("tray.png");
        using var decoded = stream is null ? null : SKBitmap.Decode(stream);
        if (decoded is null)
            return (0, []);
        const int size = 48;
        using var icon = new SKBitmap(new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        decoded.ScalePixels(icon, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        var bytes = icon.Bytes;
        for (var i = 0; i < bytes.Length; i += 4)
            (bytes[i], bytes[i + 1], bytes[i + 2], bytes[i + 3]) = (bytes[i + 3], bytes[i], bytes[i + 1], bytes[i + 2]);
        return (size, bytes);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _bus.Dispose();
    }
}
