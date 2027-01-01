using System.Buffers.Binary;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace V2Flux.KillSwitch;

/// <summary>
/// Thread-safe per-target cooldown limiter so noisy applications retrying
/// blocked TUN-bypass connections do not flood GuardHitLog or UI notices.
/// </summary>
internal sealed class WfpDropRateLimiter(TimeSpan cooldown, int maxEntries = 256)
{
    private readonly object _lock = new();
    private readonly Dictionary<string, DateTimeOffset> _lastSeen = new(StringComparer.OrdinalIgnoreCase);

    public bool TryAccept(string key, DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }
        lock (_lock)
        {
            if (_lastSeen.TryGetValue(key, out var previous) && nowUtc - previous < cooldown)
            {
                return false;
            }
            if (_lastSeen.Count >= maxEntries && !_lastSeen.ContainsKey(key))
            {
                var expiredKeys = new List<string>();
                string? oldestKey = null;
                var oldestTime = DateTimeOffset.MaxValue;
                foreach (var kv in _lastSeen)
                {
                    if (nowUtc - kv.Value >= cooldown)
                    {
                        expiredKeys.Add(kv.Key);
                    }
                    else if (kv.Value < oldestTime)
                    {
                        oldestTime = kv.Value;
                        oldestKey = kv.Key;
                    }
                }
                foreach (var expired in expiredKeys)
                {
                    _lastSeen.Remove(expired);
                }
                if (_lastSeen.Count >= maxEntries && oldestKey is not null)
                {
                    _lastSeen.Remove(oldestKey);
                }
            }
            _lastSeen[key] = nowUtc;
            return true;
        }
    }

    public void Clear()
    {
        lock (_lock) _lastSeen.Clear();
    }
}

/// <summary>
/// Subscribes to native Windows WFP NetEvent classify-drop notifications
/// (<c>FwpmNetEventSubscribe0</c>) for this guard session's block filter IDs.
/// Does not touch <c>auditpol</c> or write to the Windows Security Event Log.
/// </summary>
internal sealed class WindowsWfpNetEventMonitor
{
    internal const uint FwpmEngineCollectNetEvents = 0;
    internal const uint FwpUint32 = 3;
    internal const uint FwpmNetEventTypeClassifyDrop = 3;
    internal const uint FwpIpVersionV4 = 0;
    internal const uint FwpIpVersionV6 = 1;
    internal const uint FwpmNetEventFlagRemoteAddrSet = 0x04;
    internal const uint FwpmNetEventFlagRemotePortSet = 0x10;
    internal const uint FwpmNetEventFlagAppIdSet = 0x20;
    private const uint ErrorSuccess = 0;
    private const uint RpcAuthnWinnt = 10;
    private const int MaxAppIdBytes = 2048;

    internal static readonly TimeSpan DefaultToastGracePeriod = TimeSpan.FromSeconds(15);

    private readonly object _lock = new();
    private readonly WfpDropRateLimiter _rateLimiter = new(TimeSpan.FromSeconds(10));
    private HashSet<ulong> _blockFilterIds = [];
    private Action<string, bool>? _onBlockedTarget;
    private FwpmNetEventCallback0? _callback;
    private IntPtr _monitorEngine;
    private IntPtr _subscriptionHandle;
    private bool _enabledNetEventsByUs;
    private DateTimeOffset _startedAtUtc;
    private int _loggedFirstEvent;

    public void Start(IReadOnlyCollection<ulong> blockFilterIds, Action<string, bool> onBlockedTarget)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        Stop();

        var filterSet = new HashSet<ulong>(blockFilterIds.Where(id => id != 0));
        if (filterSet.Count == 0)
        {
            return;
        }

        lock (_lock)
        {
            _blockFilterIds = filterSet;
            _onBlockedTarget = onBlockedTarget;
            _startedAtUtc = DateTimeOffset.UtcNow;
            _rateLimiter.Clear();
            _loggedFirstEvent = 0;
        }

        try
        {
            // Use a dedicated non-dynamic WFP engine session so net-event options
            // and RPC subscriptions are isolated from the dynamic filter session.
            var session = new FwpmSession0
            {
                displayData = new() { name = "v2Flux WFP net event monitor" },
                flags = 0,
                txnWaitTimeoutInMSec = 5000,
            };
            var openStatus = FwpmEngineOpen0(null, RpcAuthnWinnt, IntPtr.Zero, in session, out var engine);
            if (openStatus != ErrorSuccess || engine == IntPtr.Zero)
            {
                ReportStatus($"v2Flux WFP net events open failed: 0x{openStatus:X8}");
                return;
            }
            _monitorEngine = engine;

            if (!TryEnableNetEvents(engine, out var enabledByUs))
            {
                Stop();
                return;
            }
            _enabledNetEventsByUs = enabledByUs;

            var callback = new FwpmNetEventCallback0(OnNetEvent);
            var subscription = new FwpmNetEventSubscription0
            {
                enumTemplate = IntPtr.Zero,
                flags = 0,
                sessionKey = Guid.Empty,
            };

            _callback = callback;
            var status = FwpmNetEventSubscribe0(engine, in subscription, callback, IntPtr.Zero, out var handle);
            if (status != ErrorSuccess)
            {
                _callback = null;
                ReportStatus($"v2Flux WFP net events subscribe failed: 0x{status:X8}");
                Stop();
                return;
            }

            _subscriptionHandle = handle;
            ReportStatus($"v2Flux WFP net events subscribed (blockFilters={filterSet.Count})");
        }
        catch (Exception ex)
        {
            ReportStatus($"v2Flux WFP net events start failed: {ex.GetType().Name}");
            Stop();
        }
    }

    public void Stop()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var engine = _monitorEngine;
        var handle = _subscriptionHandle;
        _subscriptionHandle = IntPtr.Zero;
        _monitorEngine = IntPtr.Zero;

        var unsubscribed = handle == IntPtr.Zero || engine == IntPtr.Zero;
        try
        {
            if (handle != IntPtr.Zero && engine != IntPtr.Zero)
            {
                unsubscribed = FwpmNetEventUnsubscribe0(engine, handle) == ErrorSuccess;
            }
        }
        catch (Exception ex)
        {
            ServiceLib.Common.Logging.SaveLog($"v2Flux WFP net events unsubscribe failed: {ex.GetType().Name}");
        }

        if (unsubscribed)
        {
            _callback = null;
        }
        RestoreNetEventsIfNeeded(engine);

        if (engine != IntPtr.Zero)
        {
            try
            {
                _ = FwpmEngineClose0(engine);
            }
            catch
            {
                // Best-effort close during teardown.
            }
        }

        lock (_lock)
        {
            _blockFilterIds.Clear();
            _onBlockedTarget = null;
            _rateLimiter.Clear();
            _loggedFirstEvent = 0;
        }
    }

    private static void ReportStatus(string message)
    {
        ServiceLib.Common.Logging.SaveLog(message);
    }

    [SupportedOSPlatform("windows")]
    private static bool TryEnableNetEvents(IntPtr engine, out bool enabledByUs)
    {
        enabledByUs = false;
        var alreadyEnabled = false;
        var getStatus = FwpmEngineGetOption0(engine, FwpmEngineCollectNetEvents, out var currentValPtr);
        if (getStatus == ErrorSuccess && currentValPtr != IntPtr.Zero)
        {
            try
            {
                var current = Marshal.PtrToStructure<FwpValue0>(currentValPtr);
                alreadyEnabled = current.type == FwpUint32 && current.value.ToInt64() != 0;
            }
            finally
            {
                FwpmFreeMemory0(ref currentValPtr);
            }
        }

        if (alreadyEnabled)
        {
            return true;
        }

        var enableVal = new FwpValue0 { type = FwpUint32, value = (IntPtr)1 };
        var setStatus = FwpmEngineSetOption0(engine, FwpmEngineCollectNetEvents, in enableVal);
        if (setStatus != ErrorSuccess)
        {
            ReportStatus($"v2Flux WFP net events enable failed: 0x{setStatus:X8}");
            return false;
        }
        enabledByUs = true;
        return true;
    }

    [SupportedOSPlatform("windows")]
    private void RestoreNetEventsIfNeeded(IntPtr engine)
    {
        if (!_enabledNetEventsByUs)
        {
            return;
        }
        _enabledNetEventsByUs = false;
        if (engine == IntPtr.Zero)
        {
            return;
        }
        try
        {
            var disableVal = new FwpValue0 { type = FwpUint32, value = IntPtr.Zero };
            _ = FwpmEngineSetOption0(engine, FwpmEngineCollectNetEvents, in disableVal);
        }
        catch
        {
            // Best-effort restore during teardown.
        }
    }

    private void OnNetEvent(IntPtr context, IntPtr netEventPtr)
    {
        try
        {
            if (netEventPtr == IntPtr.Zero)
            {
                return;
            }

            var ev = Marshal.PtrToStructure<FwpmNetEvent1>(netEventPtr);
            if (ev.type != FwpmNetEventTypeClassifyDrop || ev.eventDataPtr == IntPtr.Zero)
            {
                if (Interlocked.Exchange(ref _loggedFirstEvent, 1) == 0)
                {
                    ServiceLib.Common.Logging.SaveLog($"v2Flux WFP net event skipped: type={ev.type}, hasData={ev.eventDataPtr != IntPtr.Zero}");
                }
                return;
            }

            var filterId = unchecked((ulong)Marshal.ReadInt64(ev.eventDataPtr));
            Action<string, bool>? callback;
            DateTimeOffset startedAtUtc;
            lock (_lock)
            {
                if (!_blockFilterIds.Contains(filterId))
                {
                    if (Interlocked.Exchange(ref _loggedFirstEvent, 1) == 0)
                    {
                        ServiceLib.Common.Logging.SaveLog($"v2Flux WFP net event non-matching filterId={filterId} (tracked={string.Join(",", _blockFilterIds)})");
                    }
                    return;
                }
                callback = _onBlockedTarget;
                startedAtUtc = _startedAtUtc;
            }

            if (callback is null)
            {
                return;
            }

            var appName = "unknown";
            if ((ev.header.flags & FwpmNetEventFlagAppIdSet) != 0
                && ev.header.appId.data != IntPtr.Zero
                && ev.header.appId.size is > 0 and <= MaxAppIdBytes)
            {
                var appBytes = new byte[ev.header.appId.size];
                Marshal.Copy(ev.header.appId.data, appBytes, 0, appBytes.Length);
                appName = FormatAppId(appBytes);
            }

            Span<byte> addrBytes = stackalloc byte[16];
            ev.header.remoteAddr.CopyTo(addrBytes);
            var remote = FormatRemoteEndpoint(ev.header.ipVersion, addrBytes, ev.header.remotePort, ev.header.flags);
            var target = BuildHitTarget(appName, remote);
            var nowUtc = DateTimeOffset.UtcNow;
            if (!_rateLimiter.TryAccept($"{appName}|{remote}", nowUtc))
            {
                return;
            }

            var showToast = ShouldShowToast(startedAtUtc, nowUtc, DefaultToastGracePeriod);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    callback(target, showToast);
                }
                catch
                {
                    // Best-effort notification delivery off the WFP RPC callback thread.
                }
            });
        }
        catch
        {
            // Never let managed exceptions cross the native WFP RPC callback boundary.
        }
    }

    internal static bool ShouldShowToast(DateTimeOffset startedAtUtc, DateTimeOffset nowUtc, TimeSpan gracePeriod)
        => nowUtc - startedAtUtc >= gracePeriod;

    internal static string FormatAppId(ReadOnlySpan<byte> utf16Bytes)
    {
        if (utf16Bytes.Length < 2)
        {
            return "unknown";
        }
        var evenLength = utf16Bytes.Length & ~1;
        var decoded = Encoding.Unicode.GetString(utf16Bytes[..evenLength]).TrimEnd('\0').Trim();
        if (string.IsNullOrWhiteSpace(decoded))
        {
            return "unknown";
        }
        var lastSep = decoded.LastIndexOfAny(['\\', '/']);
        var fileName = lastSep >= 0 && lastSep + 1 < decoded.Length ? decoded[(lastSep + 1)..] : decoded;
        return string.IsNullOrWhiteSpace(fileName) ? "unknown" : fileName;
    }

    internal static string FormatRemoteEndpoint(uint ipVersion, ReadOnlySpan<byte> addrBytes, ushort port, uint flags)
    {
        if ((flags & FwpmNetEventFlagRemoteAddrSet) == 0)
        {
            return string.Empty;
        }
        var hasPort = (flags & FwpmNetEventFlagRemotePortSet) != 0 && port > 0;
        if (ipVersion == FwpIpVersionV4 && addrBytes.Length >= 4)
        {
            var v4 = BinaryPrimitives.ReadUInt32LittleEndian(addrBytes[..4]);
            var ip = new IPAddress([
                (byte)((v4 >> 24) & 0xFF),
                (byte)((v4 >> 16) & 0xFF),
                (byte)((v4 >> 8) & 0xFF),
                (byte)(v4 & 0xFF)
            ]);
            return hasPort ? $"{ip}:{port}" : ip.ToString();
        }
        if (ipVersion == FwpIpVersionV6 && addrBytes.Length >= 16)
        {
            var ip = new IPAddress(addrBytes[..16]);
            return hasPort ? $"[{ip}]:{port}" : ip.ToString();
        }
        return string.Empty;
    }

    internal static string BuildHitTarget(string? appName, string? remoteEndpoint)
    {
        var app = string.IsNullOrWhiteSpace(appName) ? "unknown" : appName.Trim();
        var remote = remoteEndpoint?.Trim();
        return string.IsNullOrEmpty(remote) ? app : $"{app} → {remote}";
    }

    #region WFP NetEvent interop

    [StructLayout(LayoutKind.Sequential)]
    internal struct FwpByteBlob
    {
        public uint size;
        public IntPtr data;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FwpValue0
    {
        public uint type;
        public IntPtr value;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FwpAddr16
    {
        public uint w0;
        public uint w1;
        public uint w2;
        public uint w3;

        public readonly void CopyTo(Span<byte> destination)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination[0..4], w0);
            BinaryPrimitives.WriteUInt32LittleEndian(destination[4..8], w1);
            BinaryPrimitives.WriteUInt32LittleEndian(destination[8..12], w2);
            BinaryPrimitives.WriteUInt32LittleEndian(destination[12..16], w3);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpNetEventHeaderReserved1
    {
        private readonly ulong _r0;
        private readonly ulong _r1;
        private readonly ulong _r2;
        private readonly ulong _r3;
        private readonly ulong _r4;
        private readonly ulong _r5;
        private readonly ulong _r6;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FwpmNetEventHeader1
    {
        public long timeStamp;
        public uint flags;
        public uint ipVersion;
        public byte ipProtocol;
        private readonly byte _pad0;
        private readonly byte _pad1;
        private readonly byte _pad2;
        public FwpAddr16 localAddr;
        public FwpAddr16 remoteAddr;
        public ushort localPort;
        public ushort remotePort;
        public uint scopeId;
        public FwpByteBlob appId;
        public IntPtr userId;
        // FWPM_NET_EVENT_HEADER1 appends a 56-byte reserved union (reserved1..reserved10)
        // on Windows 7+ so type sits at offset 144 and classifyDrop at offset 152 on x64.
        private readonly FwpNetEventHeaderReserved1 _reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FwpmNetEvent1
    {
        public FwpmNetEventHeader1 header;
        public uint type;
        public IntPtr eventDataPtr;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FwpmDisplayData0
    {
        public string? name;
        public string? description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmSession0
    {
        public Guid sessionKey;
        public FwpmDisplayData0 displayData;
        public uint flags;
        public uint txnWaitTimeoutInMSec;
        public uint processId;
        public IntPtr sid;
        public IntPtr username;
        [MarshalAs(UnmanagedType.Bool)] public bool kernelMode;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FwpmNetEventSubscription0
    {
        public IntPtr enumTemplate;
        public uint flags;
        public Guid sessionKey;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate void FwpmNetEventCallback0(IntPtr context, IntPtr netEvent);

    [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint FwpmEngineOpen0(string? serverName, uint authnService, IntPtr authIdentity, in FwpmSession0 session, out IntPtr engineHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineClose0(IntPtr engineHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineGetOption0(IntPtr engineHandle, uint option, out IntPtr value);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmEngineSetOption0(IntPtr engineHandle, uint option, in FwpValue0 newValue);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmNetEventSubscribe0(
        IntPtr engineHandle,
        in FwpmNetEventSubscription0 subscription,
        FwpmNetEventCallback0 callback,
        IntPtr context,
        out IntPtr eventsHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern uint FwpmNetEventUnsubscribe0(IntPtr engineHandle, IntPtr eventsHandle);

    [DllImport("fwpuclnt.dll")]
    private static extern void FwpmFreeMemory0(ref IntPtr p);

    #endregion
}
