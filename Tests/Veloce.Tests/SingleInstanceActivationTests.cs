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
