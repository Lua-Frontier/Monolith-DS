/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Buffers.Binary;
using Process = System.Diagnostics.Process;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Threading.Tasks;
using Content.Server.Administration;
using Content.Shared.Administration;
using Robust.Shared.Asynchronous;
using Robust.Shared.Console;

namespace Content.Server._LuaM.Performance;

[AdminCommand(AdminFlags.Debug)]
public sealed partial class HardwareCommand : IConsoleCommand
{
    [Dependency] private ITaskManager _tasks = default!;
    [Dependency] private ILogManager _log = default!;

    public string Command => "luam_hwinfo";
    public string Description => "Процессор, оперативная память и лимиты процесса в консоли и серверном логе.";
    public string Help => Command;

    private bool _busy;

    public void Execute(IConsoleShell shell, string argStr, string[] args)
    {
        if (args.Length != 0)
        {
            shell.WriteError(Help);
            return;
        }

        if (_busy)
        {
            shell.WriteError("Сбор данных уже выполняется.");
            return;
        }

        _busy = true;
        // Firmware and WMI queries can block. Only touch the console and logging on the game thread.
        _ = Task.Run(() =>
        {
            string report;
            try
            {
                report = Collect();
            }
            catch (Exception e)
            {
                report = $"Сведения о сервере недоступны ({e.GetType().Name}).";
            }

            _tasks.RunOnMainThread(() =>
            {
                _busy = false;
                _log.GetSawmill("luam.hwinfo").Info(report);
                if (shell.IsLocal || shell.Player?.Channel is { IsConnected: true })
                    shell.WriteLine(report);
            });
        });
    }

    private const string Unknown = "нет данных";

    internal static string Collect()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Сервер · {RuntimeInformation.OSDescription} · {RuntimeInformation.ProcessArchitecture} · {RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"Доступно .NET логических CPU — {Environment.ProcessorCount}. GC — {(GCSettings.IsServerGC ? "серверный" : "рабочей станции")}.");
        using var process = Process.GetCurrentProcess();
        sb.AppendLine($"Память процесса (RSS) — {Size(process.WorkingSet64)}, доступно по данным GC — {Size(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)}.");

        if (OperatingSystem.IsLinux())
            ReadLinux(sb);
        else if (OperatingSystem.IsWindows())
            ReadWindows(sb);
        else
            sb.AppendLine("Для этой ОС доступны только показатели процесса.");

        return sb.ToString().TrimEnd();
    }

    private static string Size(long bytes) => bytes > 0 ? $"{bytes / 1073741824d:F2} ГиБ" : Unknown;

    private static string? Read(string path)
    {
        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void ReadLinux(StringBuilder sb)
    {
        sb.AppendLine(LinuxCpu(Read("/proc/cpuinfo") ?? ""));
        var status = Read("/proc/self/status");
        if (Value(status, "Cpus_allowed_list") is { } allowed)
            sb.AppendLine($"Разрешённые CPU — {allowed}.");

        var mem = Read("/proc/meminfo");
        string Memory(string key) => long.TryParse(Value(mem, key)?.Split(' ')[0], out var kb) ? Size(kb * 1024) : Unknown;
        sb.AppendLine($"ОЗУ по данным ОС — {Memory("MemTotal")}, доступно — {Memory("MemAvailable")}.");

        const string root = "/sys/fs/cgroup";
        var group = Read("/proc/self/cgroup")?.Split('\n').FirstOrDefault(line => line.StartsWith("0::/"))?[4..];
        var path = root;
        if (!string.IsNullOrEmpty(group) && !group.Split('/').Contains(".."))
        {
            var current = Path.Join(root, group);
            if (Directory.Exists(current))
                path = current;
        }

        // Parent cgroups can impose a tighter limit even when the current group has "max".
        double? cpu = null;
        long? limit = null;
        for (var dir = path; dir != null && dir.StartsWith(root, StringComparison.Ordinal); dir = Path.GetDirectoryName(dir))
        {
            if (CpuQuota(Read(Path.Join(dir, "cpu.max"))) is { } quota)
                cpu = Math.Min(cpu ?? quota, quota);
            if (long.TryParse(Read(Path.Join(dir, "memory.max")), out var bytes) && bytes > 0)
                limit = Math.Min(limit ?? bytes, bytes);
        }

        if (cpu != null || limit != null)
            sb.AppendLine($"Лимиты cgroup v2 — CPU {cpu?.ToString("0.##") ?? Unknown}, ОЗУ {Size(limit ?? 0)}.");

        var modules = new List<string>();
        try
        {
            foreach (var entry in Directory.EnumerateDirectories("/sys/firmware/dmi/entries", "17-*"))
            {
                using var stream = File.OpenRead(Path.Join(entry, "raw"));
                var data = new byte[92];
                var read = stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
                if (Module(data.AsSpan(0, read)) is { } module)
                    modules.Add(module);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A container typically has no permission to read SMBIOS.
        }

        WriteModules(sb, modules);
    }

    private static string? Value(string? file, string key)
    {
        if (file == null)
            return null;
        foreach (var line in file.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon >= 0 && line.AsSpan(0, colon).Trim().SequenceEqual(key))
                return line[(colon + 1)..].Trim();
        }

        return null;
    }

    internal static string LinuxCpu(string info)
    {
        var processors = info.Replace("\r", "").Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Where(block => Value(block, "processor") != null).ToArray();
        var cores = new HashSet<(string Socket, string Core)>();
        foreach (var block in processors)
        {
            if (Value(block, "physical id") is not { } socket || Value(block, "core id") is not { } core)
            {
                cores.Clear();
                break;
            }
            cores.Add((socket, core));
        }

        var name = Value(info, "model name") ?? Value(info, "Hardware") ?? Unknown;
        var mhz = Value(info, "cpu MHz");
        var clock = mhz == null ? Unknown : mhz + " МГц";
        var count = cores.Count > 0 ? cores.Count.ToString() : Unknown;
        var threads = processors.Length > 0 ? processors.Length.ToString() : Unknown;
        return $"CPU — {name}. Ядер по данным ОС — {count}, потоков — {threads}.\nЧастота первого CPU при опросе — {clock}, кэш — {Value(info, "cache size") ?? Unknown}.";
    }

    internal static double? CpuQuota(string? value)
    {
        var parts = value?.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts is { Length: 2 } && long.TryParse(parts[0], out var quota) && quota > 0 &&
            long.TryParse(parts[1], out var period) && period > 0)
            return (double) quota / period;

        return null;
    }

    // SMBIOS type 17. Read only the fixed numeric fields, never strings or serial numbers.
    internal static string? Module(ReadOnlySpan<byte> data)
    {
        if (data.Length < 0x15 || data[0] != 17 || data[1] < 0x15)
            return null;

        var length = Math.Min(data.Length, data[1]);
        var size = BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
        if (size == 0)
            return null;

        long capacity = size switch
        {
            0xffff => 0,
            0x7fff when length >= 32 => (BinaryPrimitives.ReadUInt32LittleEndian(data[28..]) & 0x7fffffffL) << 20,
            0x7fff => 0,
            _ when (size & 0x8000) != 0 => (size & 0x7fffL) << 10,
            _ => (long) size << 20,
        };
        var speed = length >= 34 ? BinaryPrimitives.ReadUInt16LittleEndian(data[32..]) : 0;
        if (speed == 0xffff)
            speed = length >= 92 ? BinaryPrimitives.ReadInt32LittleEndian(data[88..]) : 0;
        return DescribeModule(capacity, data[18], speed);
    }

    private static string DescribeModule(long capacity, int code, int speed)
    {
        var type = code switch
        {
            18 => "DDR",
            19 => "DDR2",
            24 => "DDR3",
            26 => "DDR4",
            29 => "LPDDR3",
            30 => "LPDDR4",
            34 => "DDR5",
            35 => "LPDDR5",
            _ => "тип неизвестен",
        };
        var rate = speed > 0 ? $"{speed} MT/s" : "скорость неизвестна";
        return $"{Size(capacity)} {type}, {rate}";
    }

    private static void WriteModules(StringBuilder sb, List<string> modules)
    {
        if (modules.Count == 0)
        {
            sb.AppendLine("Тип и скорость модулей ОЗУ недоступны.");
            return;
        }

        foreach (var group in modules.GroupBy(m => m))
            sb.AppendLine($"ОЗУ — {group.Count()} × {group.Key}.");
    }

    [SupportedOSPlatform("windows")]
    private static void ReadWindows(StringBuilder sb)
    {
        // WMI can assign different COM dispatch IDs to the same property on different rows.
        // Query by name for every module and socket instead of caching a dynamic member lookup.
        static object? Property(object row, string key) => ((dynamic) row).Properties_.Item(key).Value;

        // Use the local WMI automation interface. No shell, external utilities or extra packages.
        var modules = new List<string>();
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator", throwOnError: true)!;
            dynamic locator = Activator.CreateInstance(locatorType)!;
            dynamic wmi = locator.ConnectServer(".", @"root\cimv2");
            foreach (object cpu in wmi.ExecQuery("SELECT Name,NumberOfCores,NumberOfLogicalProcessors,CurrentClockSpeed,MaxClockSpeed,L3CacheSize FROM Win32_Processor"))
            {
                sb.AppendLine($"CPU — {Property(cpu, "Name")}. Ядер — {Property(cpu, "NumberOfCores")}, потоков — {Property(cpu, "NumberOfLogicalProcessors")}.");
                sb.AppendLine($"Частота WMI — {Property(cpu, "CurrentClockSpeed")} МГц, максимум по WMI — {Property(cpu, "MaxClockSpeed")} МГц. L3 — {Property(cpu, "L3CacheSize")} КиБ.");
            }

            foreach (object os in wmi.ExecQuery("SELECT TotalVisibleMemorySize,FreePhysicalMemory FROM Win32_OperatingSystem"))
            {
                long total = Convert.ToInt64(Property(os, "TotalVisibleMemorySize"), CultureInfo.InvariantCulture);
                long free = Convert.ToInt64(Property(os, "FreePhysicalMemory"), CultureInfo.InvariantCulture);
                sb.AppendLine($"ОЗУ по данным ОС — {Size(total * 1024)}, свободно — {Size(free * 1024)}.");
            }

            foreach (object dimm in wmi.ExecQuery("SELECT Capacity,SMBIOSMemoryType,ConfiguredClockSpeed FROM Win32_PhysicalMemory"))
            {
                long capacity = Convert.ToInt64(Property(dimm, "Capacity"), CultureInfo.InvariantCulture);
                int type = Convert.ToInt32(Property(dimm, "SMBIOSMemoryType"), CultureInfo.InvariantCulture);
                int rate = Convert.ToInt32(Property(dimm, "ConfiguredClockSpeed"), CultureInfo.InvariantCulture);
                modules.Add(DescribeModule(capacity, type, rate));
            }
        }
        catch (Exception e)
        {
            sb.AppendLine($"WMI вернул неполные данные ({e.GetType().Name}).");
        }

        WriteModules(sb, modules);
    }
}
