using System.Buffers.Binary;
using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.NetworkManagement.WindowsFilteringPlatform;
using Windows.Win32.Security;

namespace GameLane;

/// <param name="DevicePath">The path as Windows reports it, such as \device\harddiskvolume3\x.exe, or System.</param>
/// <param name="Address">The address and port of the last blocked attempt.</param>
internal sealed record BlockedProgram(string DevicePath, int Attempts, DateTime Last, string Address);

/// <summary>
/// Blocks network traffic for every program except the allowed ones.
/// All filters belong to a dynamic Windows Filtering Platform session,
/// so Windows deletes them when this object is disposed or the process dies.
/// </summary>
internal sealed unsafe class GameMode : IDisposable
{
    const uint AuthnWinNt = 10; // RPC_C_AUTHN_WINNT
    const byte BlockWeight = 0, AllowWeight = 15;
    const byte Icmp = 1, Tcp = 6, Udp = 17, IcmpV6 = 58;

    readonly List<nint> _memory = [];
    readonly HashSet<ulong> _blockFilters = [];
    readonly Dictionary<string, List<ulong>> _allowFilters = new(StringComparer.OrdinalIgnoreCase);
    readonly Lock _lock = new();
    readonly Guid _subLayer = Guid.NewGuid();
    FWPM_ENGINE_HANDLE _engine;
    bool _open;

    GameMode() { }

    /// <param name="allowed">Full paths of the programs that keep internet.</param>
    /// <param name="optional">More programs that keep internet. One that cannot be identified is put in <see cref="Skipped"/> instead of stopping the start.</param>
    /// <param name="onlyBlock">When set, only these programs can be blocked. The self-test uses it to leave other traffic alone.</param>
    public static GameMode TurnOn(IEnumerable<string> allowed, IEnumerable<string>? onlyBlock = null, IEnumerable<string>? optional = null)
    {
        var mode = new GameMode();
        try
        {
            mode.Open();
            // One transaction: either every filter is active or none is.
            mode.InTransaction(() =>
            {
                mode.AddFilters(onlyBlock?.ToArray());
                foreach (var path in allowed) mode.AddAllowed(path);
                foreach (var path in optional ?? [])
                {
                    try { mode.AddAllowed(path); }
                    catch (InvalidOperationException) { mode.Skipped.Add(path); }
                }
            });
            return mode;
        }
        catch
        {
            mode.Dispose();
            throw;
        }
        finally
        {
            mode.FreeMemory();
        }
    }

    /// <summary>Optional programs that could not be allowed.</summary>
    public List<string> Skipped { get; } = [];

    /// <summary>Gives one more program internet while game mode is on.</summary>
    public void Allow(string path)
    {
        lock (_lock)
        {
            if (!_open || _allowFilters.ContainsKey(path)) return;
            try { InTransaction(() => AddAllowed(path)); }
            catch { _allowFilters.Remove(path); throw; }
            finally { FreeMemory(); }
        }
    }

    /// <summary>Takes internet away from a program that was allowed.</summary>
    public void Block(string path)
    {
        lock (_lock)
        {
            if (!_open || !_allowFilters.TryGetValue(path, out var ids)) return;
            InTransaction(() => { foreach (var id in ids) Check(PInvoke.FwpmFilterDeleteById0(_engine, id), "remove filter"); });
            _allowFilters.Remove(path);
        }
    }

    void AddAllowed(string path)
    {
        if (_allowFilters.ContainsKey(path)) return;
        var app = App(path);
        _allowFilters[path] = [.. Layers.Select(l => Add(l.Id, "Allow " + Path.GetFileName(path), true, app))];
    }

    void InTransaction(Action work)
    {
        Check(PInvoke.FwpmTransactionBegin0(_engine, 0), "begin transaction");
        try
        {
            work();
            Check(PInvoke.FwpmTransactionCommit0(_engine), "commit transaction");
        }
        catch
        {
            PInvoke.FwpmTransactionAbort0(_engine);
            throw;
        }
    }

    static readonly (Guid Id, bool V6)[] Layers =
    [
        (PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V4, false), (PInvoke.FWPM_LAYER_ALE_AUTH_CONNECT_V6, true),
        (PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V4, false), (PInvoke.FWPM_LAYER_ALE_AUTH_RECV_ACCEPT_V6, true),
    ];

    void Open()
    {
        var session = new FWPM_SESSION0 { flags = PInvoke.FWPM_SESSION_FLAG_DYNAMIC, displayData = Name("GameLane") };
        FWPM_ENGINE_HANDLE engine;
        Check(PInvoke.FwpmEngineOpen0(default, AuthnWinNt, null, &session, &engine), "open filter engine");
        _engine = engine;
        _open = true;
    }

    void AddFilters(string[]? onlyBlock)
    {
        var subLayer = new FWPM_SUBLAYER0 { subLayerKey = _subLayer, displayData = Name("GameLane"), weight = ushort.MaxValue };
        Check(PInvoke.FwpmSubLayerAdd0(_engine, &subLayer, default), "add sublayer");

        // Conditions on the same field are alternatives. Conditions on different fields must all match.
        var svchost = App(Path.Combine(Environment.SystemDirectory, "svchost.exe"));
        FWPM_FILTER_CONDITION0[] blockWhen = onlyBlock is null ? [] : [.. onlyBlock.Select(App)];

        foreach (var (layer, v6) in Layers)
        {
            _blockFilters.Add(Add(layer, "Block everything else", false, blockWhen));

            Add(layer, "Allow loopback", true, Loopback());
            Add(layer, "Allow local network", true, v6 ? LocalV6() : LocalV4());
            Add(layer, "Allow ping", true, Protocol(v6 ? IcmpV6 : Icmp));
            Add(layer, "Allow DNS", true, Protocol(Udp), Protocol(Tcp), RemotePort(53));
            Add(layer, "Allow DHCP", true, Protocol(Udp), RemotePort((ushort)(v6 ? 547 : 67)));
            // Covers DNS over HTTPS and certificate checks.
            Add(layer, "Allow Windows DNS service", true, svchost, Service("Dnscache"));
            Add(layer, "Allow Windows certificate service", true, svchost, Service("CryptSvc"));
        }
    }

    ulong Add(Guid layer, string name, bool allow, params FWPM_FILTER_CONDITION0[] conditions)
    {
        fixed (FWPM_FILTER_CONDITION0* first = conditions)
        {
            var filter = new FWPM_FILTER0
            {
                displayData = Name("GameLane: " + name),
                layerKey = layer,
                subLayerKey = _subLayer,
                numFilterConditions = (uint)conditions.Length,
                filterCondition = first,
                // A block that filters from other programs cannot override.
                flags = allow ? 0 : FWPM_FILTER_FLAGS.FWPM_FILTER_FLAG_CLEAR_ACTION_RIGHT,
            };
            filter.weight.type = FWP_DATA_TYPE.FWP_UINT8;
            filter.weight.Anonymous.uint8 = allow ? AllowWeight : BlockWeight;
            filter.action.type = allow ? FWP_ACTION_TYPE.FWP_ACTION_PERMIT : FWP_ACTION_TYPE.FWP_ACTION_BLOCK;
            ulong id;
            Check(PInvoke.FwpmFilterAdd0(_engine, &filter, default, &id), $"add filter '{name}'");
            return id;
        }
    }

    /// <summary>Programs this session has blocked so far, as Windows device paths.</summary>
    public HashSet<string> BlockedPrograms() => Blocked().Select(b => b.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>What game mode has blocked since it was turned on. Windows may leave out some repeated attempts.</summary>
    public List<BlockedProgram> Blocked()
    {
        lock (_lock)
        {
            if (_open) ReadBlocked();
            return [.. _blocked.Values];
        }
    }

    readonly Dictionary<string, BlockedProgram> _blocked = new(StringComparer.OrdinalIgnoreCase);
    long _lastEvent;

    void ReadBlocked()
    {
        var newest = _lastEvent;
        FWPM_NET_EVENT_ENUM_HANDLE handle;
        Check(PInvoke.FwpmNetEventCreateEnumHandle0(_engine, null, &handle), "read blocked list");
        try
        {
            const uint batch = 500;
            uint count;
            do
            {
                FWPM_NET_EVENT5** events;
                Check(PInvoke.FwpmNetEventEnum5(_engine, handle, batch, &events, &count), "read blocked list");
                for (uint i = 0; i < count; i++)
                {
                    var e = events[i];
                    if (e->type != FWPM_NET_EVENT_TYPE.FWPM_NET_EVENT_TYPE_CLASSIFY_DROP) continue;
                    if (!_blockFilters.Contains(e->Anonymous.classifyDrop->filterId)) continue;
                    var app = e->header.appId;
                    var path = app.size < 2 ? "(unknown)" : Encoding.Unicode.GetString(app.data, (int)app.size).TrimEnd('\0');
                    var time = (long)e->header.timeStamp.dwHighDateTime << 32 | (uint)e->header.timeStamp.dwLowDateTime;
                    // Windows returns the same events on every read, so only later ones are counted again.
                    var known = _blocked.TryGetValue(path, out var old);
                    if (known && time <= _lastEvent) continue;
                    newest = Math.Max(newest, time);
                    var latest = !known || time >= old!.Last.ToFileTime();
                    _blocked[path] = new BlockedProgram(path, known ? old!.Attempts + 1 : 1,
                        latest ? DateTime.FromFileTime(time) : old!.Last, latest ? RemoteAddress(e->header) : old!.Address);
                }
                void* p = events;
                PInvoke.FwpmFreeMemory0(&p);
            } while (count == batch);
        }
        finally
        {
            PInvoke.FwpmNetEventDestroyEnumHandle0(_engine, handle);
        }
        _lastEvent = newest;
    }

    static string RemoteAddress(in FWPM_NET_EVENT_HEADER3 header)
    {
        IPAddress address;
        if (header.ipVersion == FWP_IP_VERSION.FWP_IP_VERSION_V4)
            address = new IPAddress(BinaryPrimitives.ReverseEndianness(header.Anonymous2.remoteAddrV4));
        else
            fixed (void* v6 = &header.Anonymous2.remoteAddrV6) address = new IPAddress(new ReadOnlySpan<byte>(v6, 16));
        return new IPEndPoint(address, header.remotePort).ToString();
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (!_open) return;
            _open = false;
            PInvoke.FwpmEngineClose0(_engine);
        }
    }

    // Filter conditions

    FWPM_FILTER_CONDITION0 App(string path)
    {
        FWP_BYTE_BLOB* id;
        fixed (char* p = path) Check(PInvoke.FwpmGetAppIdFromFileName0(p, &id), $"identify {path}");
        var c = Condition(PInvoke.FWPM_CONDITION_ALE_APP_ID, FWP_DATA_TYPE.FWP_BYTE_BLOB_TYPE);
        c.conditionValue.Anonymous.byteBlob = Blob(new ReadOnlySpan<byte>(id->data, (int)id->size));
        void* free = id;
        PInvoke.FwpmFreeMemory0(&free);
        return c;
    }

    FWPM_FILTER_CONDITION0 Service(string name)
    {
        var sid = (SecurityIdentifier)new NTAccount("NT SERVICE", name).Translate(typeof(SecurityIdentifier));
        PSECURITY_DESCRIPTOR sd;
        uint size;
        fixed (char* sddl = $"O:SYG:SYD:(A;;CCRC;;;{sid})")
            if (!PInvoke.ConvertStringSecurityDescriptorToSecurityDescriptor(sddl, 1, &sd, &size)) throw new Win32Exception();
        var c = Condition(PInvoke.FWPM_CONDITION_ALE_USER_ID, FWP_DATA_TYPE.FWP_SECURITY_DESCRIPTOR_TYPE);
        c.conditionValue.Anonymous.sd = Blob(new ReadOnlySpan<byte>(sd.Value, (int)size));
        Marshal.FreeHGlobal((nint)sd.Value);
        return c;
    }

    static FWPM_FILTER_CONDITION0 Loopback()
    {
        var c = Condition(PInvoke.FWPM_CONDITION_FLAGS, FWP_DATA_TYPE.FWP_UINT32, FWP_MATCH_TYPE.FWP_MATCH_FLAGS_ALL_SET);
        c.conditionValue.Anonymous.uint32 = PInvoke.FWP_CONDITION_FLAG_IS_LOOPBACK;
        return c;
    }

    static FWPM_FILTER_CONDITION0 Protocol(byte protocol)
    {
        var c = Condition(PInvoke.FWPM_CONDITION_IP_PROTOCOL, FWP_DATA_TYPE.FWP_UINT8);
        c.conditionValue.Anonymous.uint8 = protocol;
        return c;
    }

    static FWPM_FILTER_CONDITION0 RemotePort(ushort port)
    {
        var c = Condition(PInvoke.FWPM_CONDITION_IP_REMOTE_PORT, FWP_DATA_TYPE.FWP_UINT16);
        c.conditionValue.Anonymous.uint16 = port;
        return c;
    }

    FWPM_FILTER_CONDITION0[] LocalV4() =>
        [.. new[] { "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "224.0.0.0/4", "255.255.255.255/32" }.Select(range =>
        {
            var net = IPNetwork.Parse(range);
            var value = (FWP_V4_ADDR_AND_MASK*)Allocate(sizeof(FWP_V4_ADDR_AND_MASK));
            value->addr = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(net.BaseAddress.GetAddressBytes());
            value->mask = uint.MaxValue << (32 - net.PrefixLength);
            var c = Condition(PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS, FWP_DATA_TYPE.FWP_V4_ADDR_MASK);
            c.conditionValue.Anonymous.v4AddrMask = value;
            return c;
        })];

    FWPM_FILTER_CONDITION0[] LocalV6() =>
        [.. new[] { "fe80::/10", "fc00::/7", "ff00::/8" }.Select(range =>
        {
            var net = IPNetwork.Parse(range);
            var value = (FWP_V6_ADDR_AND_MASK*)Allocate(sizeof(FWP_V6_ADDR_AND_MASK));
            net.BaseAddress.GetAddressBytes().CopyTo(new Span<byte>(&value->addr, 16));
            value->prefixLength = (byte)net.PrefixLength;
            var c = Condition(PInvoke.FWPM_CONDITION_IP_REMOTE_ADDRESS, FWP_DATA_TYPE.FWP_V6_ADDR_MASK);
            c.conditionValue.Anonymous.v6AddrMask = value;
            return c;
        })];

    static FWPM_FILTER_CONDITION0 Condition(Guid field, FWP_DATA_TYPE type, FWP_MATCH_TYPE match = FWP_MATCH_TYPE.FWP_MATCH_EQUAL)
    {
        var c = new FWPM_FILTER_CONDITION0 { fieldKey = field, matchType = match };
        c.conditionValue.type = type;
        return c;
    }

    // Memory that must stay in place until the filters are added

    void* Allocate(int size)
    {
        var p = NativeMemory.AllocZeroed((nuint)size);
        _memory.Add((nint)p);
        return p;
    }

    FWP_BYTE_BLOB* Blob(ReadOnlySpan<byte> bytes)
    {
        var data = (byte*)Allocate(bytes.Length);
        bytes.CopyTo(new Span<byte>(data, bytes.Length));
        var blob = (FWP_BYTE_BLOB*)Allocate(sizeof(FWP_BYTE_BLOB));
        blob->size = (uint)bytes.Length;
        blob->data = data;
        return blob;
    }

    FWPM_DISPLAY_DATA0 Name(string text)
    {
        var p = (char*)Allocate((text.Length + 1) * sizeof(char));
        text.AsSpan().CopyTo(new Span<char>(p, text.Length));
        return new FWPM_DISPLAY_DATA0 { name = p };
    }

    void FreeMemory()
    {
        foreach (var p in _memory) NativeMemory.Free((void*)p);
        _memory.Clear();
    }

    static void Check(uint error, string action)
    {
        if (error != 0) throw new InvalidOperationException($"Could not {action} (error 0x{error:X8}).");
    }
}
