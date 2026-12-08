using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Tests;

public class LocalizationTests
{
    [Fact]
    public void SetLanguage_RaisesLanguageChangedAndUpdatesText()
    {
        var localizer = Localizer.Instance;
        var raised = false;
        EventHandler handler = (_, _) => raised = true;
        localizer.LanguageChanged += handler;
        try
        {
            localizer.SetLanguage(true);
            Assert.True(localizer.IsPersian);

            raised = false;
            localizer.SetLanguage(false);

            Assert.True(raised);
            Assert.False(localizer.IsPersian);
            Assert.Equal("Close", localizer["CloseWindow"]);
        }
        finally
        {
            localizer.LanguageChanged -= handler;
            localizer.SetLanguage(false);
        }
    }
    // A SynchronizationContext that only runs posted work when Pump() is
    // called, standing in for a UI dispatcher context. Tests install it as
    // Current so Localizer captures it as the UI context.
    private class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public int PendingCount
        {
            get { lock (_queue) return _queue.Count; }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_queue) _queue.Enqueue((d, state));
        }

        public void Pump()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                        return;
                    item = _queue.Dequeue();
                }

                var previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(this);
                try
                {
                    item.Callback(item.State);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(previous);
                }
            }
        }
    }

    // Named like WPF's System.Windows.Threading.DispatcherSynchronizationContext:
    // Localizer cannot reference WPF, so it recognizes dispatcher contexts by
    // type name. This fake exercises that recognition.
    private sealed class FakeDispatcherSynchronizationContext : QueuedSynchronizationContext;

    [Fact]
    public void SetLanguage_FromOtherContext_PostsWorkToCapturedContextAndAppliesToThisInstance()
    {
        var localizer = new Localizer();
        var uiContext = new QueuedSynchronizationContext();
        var otherContext = new QueuedSynchronizationContext();
        var raised = 0;
        localizer.LanguageChanged += (_, _) => raised++;
        var original = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(uiContext);
            localizer.SetLanguage(true);
            Assert.True(localizer.IsPersian);
            localizer.SetLanguage(false);
            Assert.False(localizer.IsPersian);
            raised = 0;

            SynchronizationContext.SetSynchronizationContext(otherContext);
            localizer.SetLanguage(true);

            // Not applied inline: the change is posted to the captured context.
            Assert.False(localizer.IsPersian);
            Assert.Equal(0, raised);
            Assert.Equal(1, uiContext.PendingCount);

            uiContext.Pump();

            Assert.True(localizer.IsPersian);
            Assert.Equal(1, raised);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }

    [Fact]
    public void SetLanguage_FromNewDispatcherContext_AdoptsItAndRaisesInline()
    {
        var localizer = new Localizer();
        var firstContext = new QueuedSynchronizationContext();
        var dispatcherContext = new FakeDispatcherSynchronizationContext();
        var original = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(firstContext);
            localizer.SetLanguage(true);
            Assert.True(localizer.IsPersian);

            // A newer UI session (a recreated dispatcher) must be adopted and
            // raise inline, not post to the previous session's context.
            SynchronizationContext.SetSynchronizationContext(dispatcherContext);
            localizer.SetLanguage(false);

            Assert.False(localizer.IsPersian);
            Assert.Equal(0, firstContext.PendingCount);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }
}
