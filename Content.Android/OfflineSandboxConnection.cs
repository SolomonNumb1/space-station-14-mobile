using Android.Content;
using Android.OS;

namespace Content.Android;

internal sealed class OfflineSandboxConnection(Context context, string directory) : Java.Lang.Object, IServiceConnection
{
    private readonly string _session = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private bool _bound;

    private string ResultPath => OfflineSandboxService.ResultPath(directory, _session);

    public void Start()
    {
        using var intent = new Intent(context, typeof(OfflineSandboxService));
        intent.PutExtra(OfflineSandboxService.SessionExtra, _session);
        _bound = context.BindService(intent, this, Bind.AutoCreate);
        if (!_bound)
            _stop.Cancel();
    }

    public bool WaitForServer()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));
        try
        {
            while (!timeout.IsCancellationRequested)
            {
                if (File.Exists(ResultPath))
                {
                    switch (File.ReadAllText(ResultPath))
                    {
                        case "ready":
                            return true;
                        case "failed":
                            return false;
                    }
                }

                Task.Delay(250, timeout.Token).GetAwaiter().GetResult();
            }
        }
        catch (System.OperationCanceledException)
        {
        }

        return false;
    }

    public void Stop()
    {
        _stop.Cancel();
        if (_bound)
        {
            context.UnbindService(this);
            _bound = false;
        }

        File.Delete(ResultPath);
    }

    public void OnServiceConnected(ComponentName? name, IBinder? service) { }
    public void OnServiceDisconnected(ComponentName? name) => _stop.Cancel();
}
