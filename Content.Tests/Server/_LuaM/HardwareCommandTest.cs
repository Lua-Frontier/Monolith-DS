/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using System;
using System.Buffers.Binary;
using System.Linq;
using System.Reflection;
using Content.Server._LuaM.Performance;
using Content.Server.Administration;
using Content.Shared.Administration;
using NUnit.Framework;

namespace Content.Tests.Server._LuaM;

[TestFixture]
public sealed class HardwareCommandTest
{
    [Test]
    public void RestrictedToDebug()
    {
        var flags = typeof(HardwareCommand).GetCustomAttributes<AdminCommandAttribute>().Single().Flags;
        Assert.That(flags, Is.EqualTo(AdminFlags.Debug));
    }

    [Test]
    public void HyperthreadsAndSocketsAreCountedSeparately()
    {
        const string info = "processor : 0\nmodel name : Lab CPU\nphysical id : 0\ncore id : 0\n\n"
            + "processor : 1\nphysical id : 0\ncore id : 0\n\n"
            + "processor : 2\nphysical id : 1\ncore id : 0\n";
        var line = HardwareCommand.LinuxCpu(info);
        Assert.That(line, Does.Contain("Lab CPU").And.Contain("Ядер по данным ОС — 2").And.Contain("потоков — 3"));
        Assert.That(HardwareCommand.LinuxCpu("processor : 0"), Does.Contain("Ядер по данным ОС — нет данных"));
    }

    [Test]
    public void FractionalCpuAndUnlimitedQuota()
    {
        Assert.That(HardwareCommand.CpuQuota("150000 100000"), Is.EqualTo(1.5));
        Assert.That(HardwareCommand.CpuQuota("max 100000"), Is.Null);
        Assert.That(HardwareCommand.CpuQuota("50000 0"), Is.Null);
        Assert.That(HardwareCommand.CpuQuota(null), Is.Null);
    }

    [Test]
    public void MemoryReportsConfiguredRateAndIgnoresEmptySlots()
    {
        var data = new byte[34];
        data[0] = 17;
        data[1] = 34;
        data[18] = 26;
        Assert.That(HardwareCommand.Module(data), Is.Null);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 8192);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(21), 3200);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32), 2666);
        Assert.That(HardwareCommand.Module(data), Does.Contain("DDR4").And.Contain("2666 MT/s"));
        Assert.That(HardwareCommand.Module(data.AsSpan(0, 10)), Is.Null);
        data[1] = 24;
        Assert.That(HardwareCommand.Module(data), Does.Contain("скорость неизвестна"));
    }
}
