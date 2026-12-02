using Android.Content;
using Android.OS;

namespace Content.Android;

internal sealed class OfflineSandboxConnection(Context context, string directory) : Java.Lang.Object, IServiceConnection
{
    private readonly string _session = Guid.NewGuid().ToString("N");
    private readonly CancellationTokenSource _stop = new();
    private bool _bound;
    private Messenger? _serviceMessenger;

    public bool KeepAliveOnStop { get; set; }

    private string ResultPath => OfflineSandboxService.ResultPath(directory, _session);

    public void Start(LocalServerConfig? config = null, bool bindOnly = false)
    {
        using var intent = new Intent(context, typeof(OfflineSandboxService));
        intent.SetData(global::Android.Net.Uri.Parse($"ss14://sandbox/{_session}"));
        intent.PutExtra(OfflineSandboxService.SessionExtra, _session);
        if (config != null)
        {
            intent.PutExtra(OfflineSandboxService.MapExtra, config.MapId ?? string.Empty);
            intent.PutExtra(OfflineSandboxService.PortExtra, config.Port);
            intent.PutExtra(OfflineSandboxService.LanExtra, config.LanEnabled);
            intent.PutExtra(OfflineSandboxService.CustomDirExtra, config.CustomServerDir ?? string.Empty);
        }

        _bound = context.BindService(intent, this, bindOnly ? Bind.None : Bind.AutoCreate);
        if (!_bound && !bindOnly)
            _stop.Cancel();
    }

    public static void StartForeground(Context context, LocalServerConfig config)
    {
        using var intent = new Intent(context, typeof(OfflineSandboxService));
        intent.SetAction(OfflineSandboxService.ActionStartForeground);
        intent.PutExtra(OfflineSandboxService.MapExtra, config.MapId ?? string.Empty);
        intent.PutExtra(OfflineSandboxService.PortExtra, config.Port);
        intent.PutExtra(OfflineSandboxService.LanExtra, config.LanEnabled);
        intent.PutExtra(OfflineSandboxService.CustomDirExtra, config.CustomServerDir ?? string.Empty);

        if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
            context.StartForegroundService(intent);
        else
            context.StartService(intent);
    }

    public static void StopForeground(Context context)
    {
        using var intent = new Intent(context, typeof(OfflineSandboxService));
        intent.SetAction(OfflineSandboxService.ActionStopServer);
        context.StartService(intent);
    }

    public bool WaitForServer()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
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

                if (LocalServerConfig.TryGetServerStatus(context, directory, out var state, out _, out _, out _) &&
                    state == "ready")
                {
                    return true;
                }

                Task.Delay(250, timeout.Token).GetAwaiter().GetResult();
            }
        }
        catch (System.OperationCanceledException)
        {
        }

        return false;
    }

    public bool SendCommand(string command)
    {
        var messenger = _serviceMessenger;
        if (messenger == null || string.IsNullOrWhiteSpace(command))
            return false;

        try
        {
            var msg = Message.Obtain(null, OfflineSandboxService.MsgExecCommand);
            var bundle = new Bundle();
            bundle.PutString(OfflineSandboxService.CommandBundleKey, command);
            msg!.Data = bundle;
            messenger.Send(msg);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void RequestStopServer()
    {
        try
        {
            var messenger = _serviceMessenger;
            if (messenger != null)
            {
                var msg = Message.Obtain(null, OfflineSandboxService.MsgStopServer);
                messenger.Send(msg);
                return;
            }
        }
        catch
        {
        }

        StopForeground(context);
    }

    public void Stop()
    {
        _stop.Cancel();
        if (_bound)
        {
            try
            {
                context.UnbindService(this);
            }
            catch
            {
            }
            _bound = false;
        }

        _serviceMessenger = null;
        try
        {
            if (File.Exists(ResultPath))
                File.Delete(ResultPath);
        }
        catch
        {
        }
    }

    public void OnServiceConnected(ComponentName? name, IBinder? service)
    {
        _serviceMessenger = service != null ? new Messenger(service) : null;
    }

    public void OnServiceDisconnected(ComponentName? name)
    {
        _serviceMessenger = null;
        if (!KeepAliveOnStop)
            _stop.Cancel();
    }
}
