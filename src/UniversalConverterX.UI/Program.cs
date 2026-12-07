using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using UniversalConverterX.Core.Configuration;

namespace UniversalConverterX.UI;

public static class Program
{
    private const string MainInstanceKey = "UniversalConverterX.Main";
    private static AppInstance? _mainInstance;

    internal static AppActivationArguments InitialActivationArguments { get; private set; } = null!;
    internal static IReadOnlyList<string> InitialCommandLine { get; private set; } =
        Array.Empty<string>();

    [STAThread]
    private static void Main(string[] args)
    {
        UcxDataPaths.ApplyToProcess();
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var activationArguments = AppInstance.GetCurrent().GetActivatedEventArgs();
        var instance = AppInstance.FindOrRegisterForKey(MainInstanceKey);
        if (!instance.IsCurrent)
        {
            instance.RedirectActivationToAsync(activationArguments)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            return;
        }

        // Only the instance that stays running copies a new portable copy's
        // data over, before settings or history are opened.
        PortableDataSeeder.SeedCurrent();

        _mainInstance = instance;
        InitialActivationArguments = activationArguments;
        InitialCommandLine = args;
        _mainInstance.Activated += (_, activation) =>
            App.DispatchActivation(activation);

        Application.Start(_ =>
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(dispatcher));
            new App();
        });
    }
}
