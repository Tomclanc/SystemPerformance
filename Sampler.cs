using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Windows.Networking.Connectivity;

namespace SystemPerformance;

internal record Reading(double? Cpu, bool CpuUsesUtility, double? Memory, double? Gpu, double? Download, double? Upload,
    double? TotalMemoryGiB, string NetworkStatus, string? NetworkKind);

internal sealed class Sampler : IDisposable
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(1);
    private readonly PerformanceCounters counters = new();
    private (string Id, long Received, long Sent, long Tick)? previousNetwork;

    public Reading Read()
    {
        var (cpu, cpuUsesUtility) = counters.ReadCpu();
        var gpu = counters.ReadGpu();
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        bool hasMemory = GlobalMemoryStatusEx(ref memory) && memory.TotalPhysical > 0;
        var (down, up, networkStatus, networkKind) = ReadNetwork();

        return new(cpu, cpuUsesUtility,
            hasMemory ? 100d * (memory.TotalPhysical - memory.AvailablePhysical) / memory.TotalPhysical : null,
            gpu, down, up, hasMemory ? memory.TotalPhysical / 1073741824d : null, networkStatus, networkKind);
    }

    private (double? Down, double? Up, string Status, string? Kind) ReadNetwork()
    {
        try
        {
            Guid? preferred = GetInternetAdapterId();
            var chosen = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up && IsNetworkAdapter(adapter))
                .OrderByDescending(adapter => Guid.TryParse(adapter.Id, out Guid id) && id == preferred)
                .ThenByDescending(adapter => adapter.GetIPProperties().GatewayAddresses.Count > 0)
                .ThenByDescending(adapter => adapter.Id == previousNetwork?.Id)
                .ThenBy(adapter => adapter.Id, StringComparer.Ordinal)
                .FirstOrDefault();
            if (chosen is null)
            {
                previousNetwork = null;
                return (null, null, "未连接", null);
            }

            string kind = chosen.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "以太网";
            var statistics = chosen.GetIPStatistics();
            long now = Stopwatch.GetTimestamp();
            var prior = previousNetwork;
            previousNetwork = (chosen.Id, statistics.BytesReceived, statistics.BytesSent, now);

            if (prior is not { } last || last.Id != chosen.Id)
                return (null, null, "正在采样", kind);

            double seconds = Stopwatch.GetElapsedTime(last.Tick, now).TotalSeconds;
            if (seconds is <= 0 or > 3 || statistics.BytesReceived < last.Received || statistics.BytesSent < last.Sent)
                return (null, null, "正在采样", kind);

            return ((statistics.BytesReceived - last.Received) * 8d / seconds,
                (statistics.BytesSent - last.Sent) * 8d / seconds, "已连接", kind);
        }
        catch (NetworkInformationException)
        {
            previousNetwork = null;
            return (null, null, "暂时无法读取", null);
        }
    }

    private static bool IsNetworkAdapter(NetworkInterface adapter) => adapter.NetworkInterfaceType is
        NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet or NetworkInterfaceType.Ethernet3Megabit
        or NetworkInterfaceType.FastEthernetFx or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.GigabitEthernet;

    private static Guid? GetInternetAdapterId()
    {
        try { return NetworkInformation.GetInternetConnectionProfile()?.NetworkAdapter?.NetworkAdapterId; }
        catch (COMException) { return null; }
    }

    public void Dispose() => counters.Dispose();

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhysical, AvailablePhysical, TotalPage, AvailablePage;
        public ulong TotalVirtual, AvailableVirtual, AvailableExtendedVirtual;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}

internal sealed class PerformanceCounters : IDisposable
{
    private const uint FmtDouble = 0x200;
    private const uint NoCap = 0x8000;
    private const uint MoreData = 0x800007D2;
    private readonly IntPtr query;
    private readonly IntPtr cpuQuery;
    private readonly CpuCounter cpuUtility;
    private readonly CpuCounter cpuTime;
    private readonly IntPtr gpu;
    private IntPtr gpuBuffer;
    private uint gpuCapacity;

    public PerformanceCounters()
    {
        PdhOpenQuery(null, UIntPtr.Zero, out cpuQuery);
        cpuUtility = new(cpuQuery, @"\Processor Information(_Total)\% Processor Utility");
        cpuTime = new(cpuQuery, @"\Processor Information(_Total)\% Processor Time");
        if (PdhOpenQuery(null, UIntPtr.Zero, out query) == 0)
            PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", UIntPtr.Zero, out gpu);
    }

    public (double? Value, bool UsesUtility) ReadCpu()
    {
        if (cpuQuery == IntPtr.Zero)
            return (null, false);

        bool collected = PdhCollectQueryData(cpuQuery) == 0;
        long now = Stopwatch.GetTimestamp();
        double? utility = cpuUtility.Read(collected, now);
        double? time = cpuTime.Read(collected, now);
        return utility.HasValue ? (utility, true) : (time, false);
    }

    public double? ReadGpu()
    {
        if (gpu == IntPtr.Zero || PdhCollectQueryData(query) != 0)
            return null;

        uint capacity = gpuCapacity;
        uint status = PdhGetFormattedCounterArray(gpu, FmtDouble | NoCap, ref capacity, out uint count, gpuBuffer);
        if (status == MoreData && capacity > gpuCapacity)
        {
            gpuBuffer = Marshal.ReAllocHGlobal(gpuBuffer, (IntPtr)capacity);
            gpuCapacity = capacity;
            status = PdhGetFormattedCounterArray(gpu, FmtDouble | NoCap, ref capacity, out count, gpuBuffer);
        }
        if (status != 0)
            return null;

        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        int itemSize = Marshal.SizeOf<CounterItem>();
        for (int i = 0; i < count; i++)
        {
            var item = Marshal.PtrToStructure<CounterItem>(IntPtr.Add(gpuBuffer, i * itemSize));
            if (!IsValid(item.Reading))
                continue;

            string instance = Marshal.PtrToStringUni(item.Name) ?? "";
            int start = instance.IndexOf("_luid_", StringComparison.OrdinalIgnoreCase);
            int end = instance.IndexOf("_engtype_", StringComparison.OrdinalIgnoreCase);
            if (start < 0 || end <= start)
                continue;

            string engine = instance[start..end];
            totals[engine] = totals.GetValueOrDefault(engine) + Math.Max(0, item.Reading.Value);
        }

        return totals.Count > 0 ? Math.Clamp(totals.Values.Max(), 0, 100) : null;
    }

    private static bool IsValid(CounterValue value) => value.Status is 0 or 1 && double.IsFinite(value.Value);

    private sealed class CpuCounter
    {
        private readonly IntPtr handle;
        private (RawCounter Value, long Tick)? previous;

        public CpuCounter(IntPtr queryHandle, string path)
        {
            if (queryHandle != IntPtr.Zero)
                PdhAddEnglishCounter(queryHandle, path, UIntPtr.Zero, out handle);
        }

        public double? Read(bool collected, long now)
        {
            if (!collected || handle == IntPtr.Zero
                || PdhGetRawCounterValue(handle, IntPtr.Zero, out var current) != 0
                || current.Status is not (0 or 1))
            {
                previous = null;
                return null;
            }

            var baseline = previous;
            previous = (current, now);

            // Use monotonic time because the counters can have different raw units.
            if (baseline is not { } sample || Stopwatch.GetElapsedTime(sample.Tick, now).TotalSeconds is < 0.75 or > 1.5)
                return null;

            var start = sample.Value;
            return PdhCalculateCounterFromRawValue(handle, FmtDouble, ref current, ref start, out var value) == 0
                && IsValid(value) ? Math.Clamp(value.Value, 0, 100) : null;
        }
    }

    public void Dispose()
    {
        Marshal.FreeHGlobal(gpuBuffer);
        if (query != IntPtr.Zero)
            PdhCloseQuery(query);
        if (cpuQuery != IntPtr.Zero)
            PdhCloseQuery(cpuQuery);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue { public uint Status; public double Value; }

    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem { public IntPtr Name; public CounterValue Reading; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RawCounter
    {
        public uint Status;
        public System.Runtime.InteropServices.ComTypes.FILETIME Timestamp;
        public long FirstValue, SecondValue;
        public uint MultiCount;
    }

    [DllImport("pdh.dll", EntryPoint = "PdhOpenQueryW", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string? source, UIntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", EntryPoint = "PdhAddEnglishCounterW", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, UIntPtr data, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll")]
    private static extern uint PdhGetRawCounterValue(IntPtr counter, IntPtr type, out RawCounter value);

    [DllImport("pdh.dll")]
    private static extern uint PdhCalculateCounterFromRawValue(IntPtr counter, uint format, ref RawCounter current,
        ref RawCounter older, out CounterValue value);

    [DllImport("pdh.dll", EntryPoint = "PdhGetFormattedCounterArrayW")]
    private static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
