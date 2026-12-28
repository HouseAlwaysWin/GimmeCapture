using System;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using GimmeCapture.Services.Abstractions;
using GimmeCapture.Services.Core.Infrastructure;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;

namespace GimmeCapture.Services.Platforms.Windows;

/// <summary>
/// Run-on-startup for the Store edition (<see cref="StorePackage"/>): the startup task its manifest declares, switched on
/// and off. Windows lists it in Task Manager as it does a Run value, and one switched off there stays off.
/// </summary>
[SupportedOSPlatform("windows10.0.17763.0")]
internal sealed class StoreStartupRegistrationService : IStartupRegistrationService
{
    // The callers are on the UI thread, and the first WinRT call of a run loads its libraries.
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(200);

    private readonly Lock _gate = new();
    private Task _work = Task.CompletedTask;
    private volatile bool _disabledByOs;

    public void SetStartup(bool runOnStartup) => Queue(async () =>
    {
        StartupTask task = await StartupTask.GetAsync(StorePackage.StartupTaskId);
        StartupTaskState state = task.State;
        if (runOnStartup && state == StartupTaskState.Disabled)
        {
            state = await task.RequestEnableAsync();
            AppLog.Information("StartupRegistration", $"startup task asked for -> {state}");
        }
        else if (!runOnStartup && state == StartupTaskState.Enabled)
        {
            task.Disable();
            state = task.State;
            AppLog.Information("StartupRegistration", $"startup task switched off -> {state}");
        }

        Note(state);
    });

    /// <summary>Always: the task is part of the package, and nothing can delete it as it can a Run value.</summary>
    public bool IsRegistered() => true;

    public bool IsDisabledByOs()
    {
        Queue(async () => Note((await StartupTask.GetAsync(StorePackage.StartupTaskId)).State));
        Task work;
        lock (_gate)
        {
            work = _work;
        }

        work.Wait(LongestWait);
        return _disabledByOs;
    }

    private void Note(StartupTaskState state) =>
        _disabledByOs = state is StartupTaskState.DisabledByUser or StartupTaskState.DisabledByPolicy;

    // One after another, in the order asked for.
    private void Queue(Func<Task> work)
    {
        lock (_gate)
        {
            _work = _work.ContinueWith(_ => RunAsync(work), TaskScheduler.Default).Unwrap();
        }
    }

    private static async Task RunAsync(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warning("StartupRegistration.StoreTask", ex);
        }
    }

    /// <summary>Whether Windows started this process through the startup task.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool StartedAtSignIn()
    {
        try
        {
            return AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask;
        }
        catch (Exception)
        {
            return false; // the window opens, as for a start by hand; the log is not up yet
        }
    }
}
