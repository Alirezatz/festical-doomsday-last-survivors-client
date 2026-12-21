using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

// 1. Embedded catalogs and locales are available without extra files.
Console.WriteLine($"Core assembly: {typeof(BackendService).Assembly.GetName().Name} " +
                  $"{typeof(BackendService).Assembly.GetName().Version}");
Console.WriteLine($"Languages loaded from embedded locales: {Localizer.Instance.Languages.Count}");

// 2. Optionally inspect an account file without connecting.
if (args.Length > 0)
{
    AccountStore.Validate(args[0]);
    var account = new AccountSession(args[0]);
    Console.WriteLine($"Account: {account.AccountId} ({account.CaptureFileName})");
}

// 3. Start the shared backend in-process and verify the event stream with ping/pong.
var pong = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
using var bridge = new BackendBridge(element =>
{
    if (element.TryGetProperty("type", out var type) && type.GetString() == "pong")
        pong.TrySetResult();
});
bridge.Start();
bridge.Send(new { action = "ping" });

var completed = await Task.WhenAny(pong.Task, Task.Delay(TimeSpan.FromSeconds(5)));
if (completed == pong.Task)
{
    Console.WriteLine("Backend ping/pong: OK");
    return 0;
}

Console.Error.WriteLine("Backend ping/pong: timed out");
return 1;
