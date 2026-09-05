using System;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Veloce.Core.SingleInstance;
using Xunit;

namespace Veloce.Tests;

public sealed class SingleInstanceActivationTests : IsolatedTest
{
    [Fact]
    public async Task PrimaryListener_ReceivesSecondaryActivation_WithoutCreatingAnotherWindow()
    {
        var coordinator = new WindowActivationCoordinator();
        var target = new FakeWindow { IsVisibleValue = true };
        coordinator.AttachWindow(target);
        string pipeName = NewPipeName();

        using var listener = new SingleInstanceActivationListener(pipeName, coordinator.RequestActivationAsync);
        listener.Start();

        Assert.True(await SingleInstanceActivationClient.TrySendActivationAsync(pipeName, TimeSpan.FromSeconds(2)));
        await WaitUntilAsync(() => target.ActivateCalls == 1);

        Assert.Equal(0, target.ShowCalls);
        Assert.Equal(1, target.ActivateCalls);
        Assert.Equal(1, target.BringToForegroundCalls);
    }

    [Fact]
    public async Task ActivationBeforeWindowCreation_IsAppliedWhenWindowAttaches()
    {
        var coordinator = new WindowActivationCoordinator();
        var requestHandled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string pipeName = NewPipeName();
        using var listener = new SingleInstanceActivationListener(pipeName, async () =>
        {
            await coordinator.RequestActivationAsync();
            requestHandled.TrySetResult();
        });
        listener.Start();

        Assert.True(await SingleInstanceActivationClient.TrySendActivationAsync(pipeName, TimeSpan.FromSeconds(2)));
        await requestHandled.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var target = new FakeWindow { IsVisibleValue = false, IsMinimizedValue = true };
        coordinator.AttachWindow(target);

        Assert.Equal(1, target.ShowCalls);
        Assert.Equal(1, target.RestoreCalls);
        Assert.Equal(1, target.ActivateCalls);
        Assert.Equal(1, target.BringToForegroundCalls);
        Assert.True(target.IsVisible);
        Assert.False(target.IsMinimized);
    }

    [Fact]
    public async Task RepeatedActivation_RestoresHiddenOrMinimizedWindowWithoutDuplicateShow()
    {
        var coordinator = new WindowActivationCoordinator();
        var target = new FakeWindow { IsVisibleValue = false, IsMinimizedValue = true };
        coordinator.AttachWindow(target);

        await coordinator.RequestActivationAsync();
        await coordinator.RequestActivationAsync();

        Assert.Equal(1, target.ShowCalls);
        Assert.Equal(1, target.RestoreCalls);
        Assert.Equal(2, target.ActivateCalls);
        Assert.Equal(2, target.BringToForegroundCalls);
    }

    [Fact]
    public async Task UnknownMessage_IsIgnoredAndListenerContinuesServingActivation()
    {
        int activationCount = 0;
        string pipeName = NewPipeName();
        using var listener = new SingleInstanceActivationListener(pipeName, () =>
        {
            Interlocked.Increment(ref activationCount);
            return Task.CompletedTask;
        });
        listener.Start();

        await SendRawMessageAsync(pipeName, "not-an-activation-command");
        await Task.Delay(100);
        Assert.Equal(0, Volatile.Read(ref activationCount));

        Assert.True(await SingleInstanceActivationClient.TrySendActivationAsync(pipeName, TimeSpan.FromSeconds(2)));
        await WaitUntilAsync(() => Volatile.Read(ref activationCount) == 1);
        Assert.Equal(1, Volatile.Read(ref activationCount));
    }

    [Fact]
    public async Task ListenerStop_CancelsAndCompletesWithoutLeakingThePipe()
    {
        var listener = new SingleInstanceActivationListener(NewPipeName(), () => Task.CompletedTask);
        listener.Start();

        await listener.StopAsync();
        await listener.Completion;
        listener.Dispose();
    }


    [Fact]
    public async Task StopWhileWaitingForConnection_CompletesWithinTimeout()
    {
        using var listener = new SingleInstanceActivationListener(NewPipeName(), () => Task.CompletedTask);
        listener.Start();

        await listener.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(listener.IsRunning);
    }

    [Fact]
    public async Task StopWhileReadingConnectedClient_CompletesWithinTimeout()
    {
        string pipeName = NewPipeName();
        using var listener = new SingleInstanceActivationListener(pipeName, () => Task.CompletedTask);
        listener.Start();
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await client.ConnectAsync(timeout.Token);

        await listener.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(listener.IsRunning);
    }

    [Fact]
    public async Task StopDoesNotWaitForDelayedDispatcherLikeCallback()
    {
        string pipeName = NewPipeName();
        var callbackStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCallback = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new SingleInstanceActivationListener(pipeName, async cancellationToken =>
        {
            callbackStarted.TrySetResult();
            await releaseCallback.Task;
            cancellationToken.ThrowIfCancellationRequested();
        });
        listener.Start();

        Assert.True(await SingleInstanceActivationClient.TrySendActivationAsync(pipeName, TimeSpan.FromSeconds(2)));
        await callbackStarted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        await listener.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));
        releaseCallback.TrySetResult();

        Assert.False(listener.IsRunning);
    }

    [Fact]
    public async Task StopAndDisposeAreIdempotent()
    {
        var listener = new SingleInstanceActivationListener(NewPipeName(), () => Task.CompletedTask);
        listener.Start();

        await Task.WhenAll(listener.StopAsync(), listener.StopAsync()).WaitAsync(TimeSpan.FromSeconds(2));
        Assert.False(listener.IsRunning);

        var disposableListener = new SingleInstanceActivationListener(NewPipeName(), () => Task.CompletedTask);
        disposableListener.Start();
        disposableListener.Dispose();
        disposableListener.Dispose();
        await disposableListener.Completion.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(disposableListener.IsRunning);
    }

    [Fact]
    public async Task StartThenImmediateStop_IsSafe()
    {
        var listener = new SingleInstanceActivationListener(NewPipeName(), () => Task.CompletedTask);
        listener.Start();
        listener.Start();

        await listener.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(listener.IsRunning);
    }

    [Fact]
    public async Task ActivationAfterStop_IsNotDelivered()
    {
        int activationCount = 0;
        string pipeName = NewPipeName();
        using var listener = new SingleInstanceActivationListener(pipeName, () =>
        {
            Interlocked.Increment(ref activationCount);
            return Task.CompletedTask;
        });
        listener.Start();
        await listener.StopAsync().WaitAsync(TimeSpan.FromSeconds(2));

        Assert.False(await SingleInstanceActivationClient.TrySendActivationAsync(pipeName, TimeSpan.FromMilliseconds(200)));
        Assert.Equal(0, Volatile.Read(ref activationCount));
    }

    [Fact]
    public async Task ConcurrentActivationRequests_ReuseTheSameWindowTarget()
    {
        var coordinator = new WindowActivationCoordinator();
        var target = new FakeWindow { IsVisibleValue = false, IsMinimizedValue = true };
        coordinator.AttachWindow(target);
        string pipeName = NewPipeName();
        using var listener = new SingleInstanceActivationListener(pipeName, coordinator.RequestActivationAsync);
        listener.Start();

        var requests = new Task<bool>[8];
        for (int i = 0; i < requests.Length; i++)
        {
            requests[i] = SingleInstanceActivationClient.TrySendActivationAsync(pipeName, TimeSpan.FromSeconds(2));
        }

        Assert.All(await Task.WhenAll(requests), Assert.True);
        await WaitUntilAsync(() => target.ActivateCalls == requests.Length);

        Assert.Equal(1, target.ShowCalls);
        Assert.Equal(1, target.RestoreCalls);
        Assert.Equal(requests.Length, target.BringToForegroundCalls);
    }

    private static string NewPipeName() => $"Veloce.Tests.SingleInstance.{Guid.NewGuid():N}";

    private static async Task SendRawMessageAsync(string pipeName, string message)
    {
        using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        await client.ConnectAsync(timeout.Token);
        byte[] payload = Encoding.UTF8.GetBytes(message);
        await client.WriteAsync(payload.AsMemory(0, payload.Length), timeout.Token);
        await client.FlushAsync(timeout.Token);
    }

    private static async Task WaitUntilAsync(Func<bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while (!predicate())
        {
            await Task.Delay(20, timeout.Token);
        }
    }

    private sealed class FakeWindow : IWindowActivationTarget
    {
        public bool IsVisibleValue { get; set; }
        public bool IsMinimizedValue { get; set; }
        public int ShowCalls { get; private set; }
        public int RestoreCalls { get; private set; }
        public int ActivateCalls { get; private set; }
        public int BringToForegroundCalls { get; private set; }

        public bool IsVisible => IsVisibleValue;
        public bool IsMinimized => IsMinimizedValue;

        public void Show()
        {
            ShowCalls++;
            IsVisibleValue = true;
        }

        public void Restore()
        {
            RestoreCalls++;
            IsMinimizedValue = false;
        }

        public void Activate() => ActivateCalls++;
        public void BringToForeground() => BringToForegroundCalls++;
    }
}
