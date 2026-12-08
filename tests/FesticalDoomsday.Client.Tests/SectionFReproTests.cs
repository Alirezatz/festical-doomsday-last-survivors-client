using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Wpf;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using WpfApp = FesticalDoomsday.Client.Wpf.App;

namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// Section F repro: Localizer.LanguageChanged can be raised on a thread that
/// does not own a WPF window (in the test process, the Avalonia golden tests
/// raise it on the Avalonia headless thread while a WPF MainWindow created
/// through the WPF app's StartupUri is still subscribed). WPF handlers must
/// marshal to their own Dispatcher instead of touching DependencyObjects
/// cross-thread. Single Fact: WPF allows one Application per AppDomain, so
/// this reuses the app WpfWindowSmokeTests may have created.
/// </summary>
[Collection("UiTests")]
public class SectionFReproTests
{
    [Fact]
    public void LanguageChangedHandlers_SurviveOffThreadRaise()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { Body(); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(90)))
            throw new Xunit.Sdk.XunitException("STA repro thread hung");
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static WpfApp GetOrCreateApp()
    {
        if (Application.Current is WpfApp existing)
            return existing;
        var app = new WpfApp();
        app.InitializeComponent();
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        return app;
    }

    private static void Pump()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        dispatcher.Invoke(() => { }, DispatcherPriority.Render);
    }

    /// <summary>Invokes a private LanguageChanged handler on a bare background
    /// thread (no SynchronizationContext), as the Avalonia test thread does
    /// to a still-subscribed WPF window.</summary>
    private static void InvokeHandlerOffThread(object target, Type handlerType)
    {
        var method = handlerType.GetMethod("LanguageChanged",
                BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException($"no LanguageChanged on {handlerType}");
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { method.Invoke(target, new object?[] { null, EventArgs.Empty }); }
            catch (TargetInvocationException tie) { failure = tie.InnerException; }
            catch (Exception ex) { failure = ex; }
        });
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(30));
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(
                $"LanguageChanged handler threw off-thread: {failure.GetType().Name}: {failure.Message}");
    }

    private static void Body()
    {
        var app = GetOrCreateApp();
        Pump();

        var account = new AccountSession("sectionf-repro.json");
        var windows = new List<(object Target, Type HandlerType, Window Window)>();

        // Prefer the StartupUri-created MainWindow when this thread created
        // the app (it is then owned by this thread). If an earlier test
        // created and closed it, it belongs to a dead dispatcher: build a
        // fresh MainWindow on this thread instead.
        MainWindow? startupMain = null;
        try { startupMain = app.MainWindow as MainWindow; }
        catch (InvalidOperationException) { /* app owned by another (dead) thread */ }
        var startupOwnedHere = false;
        if (startupMain is not null)
        {
            try { startupOwnedHere = startupMain.Dispatcher.CheckAccess(); }
            catch (InvalidOperationException) { /* owned by another (dead) thread */ }
        }
        var main = startupOwnedHere ? startupMain! : new MainWindow();
        windows.Add((main, typeof(MainWindow), main));

        var inventory = new InventoryWindow(account);
        windows.Add((inventory, typeof(AccountWindow), inventory));

        var refinery = new RefineryWindow(account);
        windows.Add((refinery, typeof(RefineryWindow), refinery));

        try
        {
            // Raise on this window's dispatcher thread: a bare STA thread may
            // have no SynchronizationContext installed, in which case
            // Localizer posts to a context captured by an earlier (dead)
            // test session and the language silently never changes.
            main.Dispatcher.Invoke(() => Localizer.Instance.SetLanguage(true));
            foreach (var (target, handlerType, _) in windows)
            {
                InvokeHandlerOffThread(target, handlerType);
                Pump();
            }
            Assert.Equal(FlowDirection.RightToLeft, inventory.FlowDirection);
            Assert.Equal(FlowDirection.RightToLeft, refinery.FlowDirection);
        }
        finally
        {
            foreach (var (_, _, window) in windows)
                window.Close();
            try { main.Dispatcher.Invoke(() => Localizer.Instance.SetLanguage(false)); }
            catch (InvalidOperationException) { Localizer.Instance.SetLanguage(false); }
        }
    }
}
