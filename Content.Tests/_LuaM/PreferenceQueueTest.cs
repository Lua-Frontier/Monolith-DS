/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Content.Server.Database;
using NUnit.Framework;
using Robust.Shared.Network;

namespace Content.Tests._LuaM;

[TestFixture]
public sealed class PreferenceQueueTest
{
    [Test]
    public async Task OrdersOnePlayersWritesAndReadsEvenAfterFailure()
    {
        var queue = new ServerDbManager.PreferenceQueue();
        var user = new NetUserId(Guid.NewGuid());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new List<int>();
        var first = queue.Run(user, () => gate.Task);
        var second = queue.Run(user, () =>
        {
            order.Add(2);
            return Task.FromException(new InvalidOperationException());
        });
        var third = queue.Run(user, () =>
        {
            order.Add(3);
            return Task.CompletedTask;
        });
        var read = queue.Run(user, () => Task.FromResult(order.ToArray()));

        Assert.That(order, Is.Empty);
        Assert.That(read.IsCompleted, Is.False);
        var other = queue.Run(new NetUserId(Guid.NewGuid()), () => Task.CompletedTask);
        Assert.That(other.IsCompletedSuccessfully);
        gate.SetResult();
        await Task.WhenAll(first, third, read).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.ThrowsAsync<InvalidOperationException>(async () => await second);
        Assert.That(await read, Is.EqualTo(new[] { 2, 3 }));
    }
}
