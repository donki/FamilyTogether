using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.Net;
using Android.OS;
using AndroidX.Core.App;
using FamilyTogether.Core;
using FamilyTogether.Mobile.Services;
using FamilyTogether.Mobile.Services.Native;
using AndroidLocation = Android.Locations.Location;

namespace FamilyTogether.Mobile.Platforms.Android;

/// <summary>
/// Servicio en primer plano de tipo <c>location</c> que comparte la posición con los grupos
/// (ARQUITECTURA §8, Mobile §10). Es el de Hiker, pero con un umbral de 25 m en vez de grabación
/// continua. Lo que se hace con cada lectura y el ciclo de 60 s están en <see cref="SharingEngine"/>,
/// y qué se pide al sistema y cuándo, en <see cref="SharingService"/> (los dos sin Android,
/// probados); aquí solo quedan las llamadas al sistema (<see cref="ISharingSystem"/>) y escucharlo.
/// </summary>
/// <remarks>
/// <para><b>Sin Google Play Services.</b> <see cref="LocationManager"/> del sistema, siempre con
/// <c>minDistance = 25 m</c>. Qué proveedores y cada cuánto lo decide <see cref="LocationPlan"/>
/// (2026-10-06, batería, SC-005): moviéndose, <c>GPS_PROVIDER</c> y <c>NETWORK_PROVIDER</c> cada
/// 30 s; quieto (el sensor de movimiento significativo no ha saltado en 5 min), el GPS apagado y
/// solo la red cada 5 min y la pasiva. El <c>minDistance</c> no apaga el GPS: solo filtra lo que se
/// entrega; por eso hay que quitar la petición del GPS cuando no hace falta.</para>
/// <para>El paso a quieto lo comprueba una alarma de <see cref="AlarmManager"/> (que despierta
/// aunque el móvil duerma, a diferencia del temporizador del ciclo, que se para con la CPU): si no,
/// con el móvil dormido en un cajón, el GPS se quedaría buscando satélites.</para>
/// <para><b>Latido</b> (2026-10-12, <see cref="SendPolicy"/>): la posición sale al moverse o, como
/// mucho, cada hora. Con el móvil quieto del todo el sistema no entrega lecturas (el
/// <c>minDistance</c>), así que una alarma <c>setAndAllowWhileIdle</c> (<see cref="HeartbeatReceiver"/>,
/// que también salta en Doze, sin permiso de alarmas exactas) despierta al servicio a la hora de la
/// última enviada; si toca, pide una lectura suelta (<see cref="SharingService.RequestFreshFix"/>: la
/// red, o el GPS con tiempo máximo) y el motor la envía como latido.</para>
/// <para>Solo coge la CPU (bloqueo parcial con tiempo máximo) mientras procesa, no de forma
/// continua como Hiker, que solo graba durante una ruta. <b>Con la pantalla apagada</b>
/// (2026-10-15) el bloqueo se coge en el mismo momento en que llega la posición, el movimiento o
/// la alarma, antes de pasar el trabajo a otro hilo: si no, el móvil puede volver a dormirse entre
/// la entrega y el envío. El bloqueo lleva la cuenta de quién lo tiene (varios trabajos a la vez)
/// y se suelta al terminar el último.</para>
/// <para><b>Lo que no sale a la primera</b> (sin red, Doze, el servidor falla) no espera al ciclo
/// de 60 s, que es un temporizador y se para con la CPU dormida: el motor pide una alarma de
/// reintento (también en Doze) y el servicio vacía la cola en cuanto Android avisa de que vuelve la
/// red.</para>
/// </remarks>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeLocation)]
public class LocationSharingForegroundService : Service, ILocationListener, ISharingSystem, AlarmManager.IOnAlarmListener
{
    private static volatile bool _running;

    /// <summary>El servicio vivo, para la alarma del latido (<see cref="HeartbeatReceiver"/>).</summary>
    private static LocationSharingForegroundService? _instance;

    /// <summary>Código del <see cref="PendingIntent"/> de la alarma del latido.</summary>
    private const int HeartbeatRequestCode = 7301;

    /// <summary>Código del <see cref="PendingIntent"/> de la alarma de reintento de lo pendiente.</summary>
    private const int RetryRequestCode = 7302;

    /// <summary>Acción de la alarma de reintento (la recibe <see cref="HeartbeatReceiver"/>).</summary>
    internal const string RetryAction = "com.socratic.familytogether.RETRY_PENDING";

    /// <summary>Verdadero mientras el servicio está vivo y en primer plano.</summary>
    public static bool IsRunning => _running;

    private readonly SharingService _sharing;
    private LocationManager? _locationManager;
    private NetworkWatcher? _network;
    private readonly MotionWatch _motion;
    private Action<DateTimeOffset>? _moved;

    public LocationSharingForegroundService()
    {
        _sharing = new SharingService(this);
        _motion = new SignificantMotion(this).Watch;
    }

#if DEBUG
    /// <summary>El servicio vivo para el extra de depuración del movimiento (<see cref="DebugMotionReceiver"/>).</summary>
    internal static IDebugMotionTarget? DebugTarget => _instance is { } service && _running ? new DebugMotionTarget(service) : null;

    private sealed class DebugMotionTarget(LocationSharingForegroundService service) : IDebugMotionTarget
    {
        public void SetFakeSensor(bool on)
        {
            // Primero se desarma el de antes (real o fingido), luego se guarda y se vuelve a armar.
            var listening = service._moved is not null;
            if (listening)
                service._motion.Stop();
            DebugMotionReceiver.SaveFakeSensor(on);
            if (listening)
            {
                service._motion.Start();
                service._sharing.MotionRearmed();
            }
        }

        public bool Trigger(DateTimeOffset now)
        {
            if (!_running || service._moved is null)
                return false;
            service._motion.Triggered(now);
            return true;
        }
    }
#endif

    // ==================================================================================
    //  Arranque y parada (desde LocationSharing y BootReceiver)
    // ==================================================================================

    /// <summary>Arranca el servicio. Quien llama ya ha comprobado el permiso de ubicación.</summary>
    internal static bool StartService(Context context) =>
        SharingService.TryStartService(() =>
        {
            var intent = new Intent(context, typeof(LocationSharingForegroundService));
            if (OperatingSystem.IsAndroidVersionAtLeast(26))
                context.StartForegroundService(intent);
            else
                context.StartService(intent);
        });

    internal static void StopService(Context context) =>
        SharingService.TryStopService(() => context.StopService(new Intent(context, typeof(LocationSharingForegroundService))));

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId) =>
        _sharing.StartCommand(TryStartInForeground, StopSelf, () =>
        {
            _running = true;
            _instance = this;
        })
            ? StartCommandResult.Sticky
            : StartCommandResult.NotSticky;

    public override void OnDestroy()
    {
        _running = false;
        if (ReferenceEquals(_instance, this))
            _instance = null;

        _sharing.Destroy(() =>
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(24))
                StopForeground(StopForegroundFlags.Remove);
            else
                StopForeground(true);
        });

        base.OnDestroy();
    }

    /// <summary>La alarma del latido (<see cref="HeartbeatReceiver"/>): mira si toca y la reprograma.</summary>
    internal static void OnHeartbeatAlarm()
    {
        if (_instance is { } service && _running)
            service._sharing.OnHeartbeatAlarm();
    }

    /// <summary>La alarma de reintento (<see cref="HeartbeatReceiver"/>): una vuelta del ciclo, despierta.</summary>
    internal static void OnRetryAlarm()
    {
        if (_instance is { } service && _running)
            service._sharing.OnRetryAlarm();
    }

    // ==================================================================================
    //  Notificación fija
    // ==================================================================================

    private bool TryStartInForeground()
    {
        try
        {
            Notifier.EnsureChannels(this);

            var launch = new Intent(this, typeof(MainActivity));
            launch.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
            var pending = PendingIntent.GetActivity(this, 0, launch,
                PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

            // Cada Set* del binding devuelve un Builder anulable: se llama sobre la misma variable.
            var builder = new NotificationCompat.Builder(this, NotificationRules.ChannelService);
            builder.SetContentTitle(NotificationRules.Text("ServiceNotifTitle", "Sharing your location"));
            builder.SetContentText(NotificationRules.Text("ServiceNotifText", "Your groups can see where you are."));
            builder.SetSmallIcon(Resource.Drawable.ic_notification);
            builder.SetOngoing(true);
            builder.SetShowWhen(false);
            builder.SetContentIntent(pending);
            builder.SetCategory(NotificationCompat.CategoryService);
            builder.SetPriority((int)NotificationPriority.Low);
            builder.SetForegroundServiceBehavior(NotificationCompat.ForegroundServiceImmediate);
            var notification = builder.Build()
                ?? throw new InvalidOperationException("NotificationCompat.Builder.Build() devolvió null");

            if (OperatingSystem.IsAndroidVersionAtLeast(29))
                StartForeground(NotificationRules.ServiceNotificationId, notification, ForegroundService.TypeLocation);
            else
                StartForeground(NotificationRules.ServiceNotificationId, notification);

            return true;
        }
        catch (Exception ex)
        {
            // Android 14+: SecurityException si falta el permiso de ubicación; Android 12+:
            // ForegroundServiceStartNotAllowedException si se arrancó desde segundo plano sin exención.
            NativeLog.Error("No se pudo poner el servicio de ubicación en primer plano.", ex);
            return false;
        }
    }

    // ==================================================================================
    //  Lo que llega del sistema
    // ==================================================================================

    public void OnLocationChanged(AndroidLocation location) =>
#if DEBUG
        _sharing.Deliver(DebugMotion.Apply(ToReading(location)));
#else
        _sharing.Deliver(ToReading(location));
#endif

    public void OnProviderDisabled(string provider) => _sharing.ProviderChanged(provider, false);

    public void OnProviderEnabled(string provider) => _sharing.ProviderChanged(provider, true);

    public void OnStatusChanged(string? provider, [global::Android.Runtime.GeneratedEnum] Availability status, Bundle? extras) { }

    /// <summary>La alarma de «quieto».</summary>
    public void OnAlarm() => _sharing.OnStillAlarm();

    private static LocationReading ToReading(AndroidLocation location) =>
        new(location.Provider, location.Latitude, location.Longitude,
            location.HasAccuracy ? location.Accuracy : null, location.HasSpeed ? location.Speed : null,
            DateTimeOffset.FromUnixTimeMilliseconds(location.Time));

    // ==================================================================================
    //  ISharingSystem: las llamadas al sistema, sin decidir nada
    // ==================================================================================

    public bool IsPermissionError(Exception ex) => ex is Java.Lang.SecurityException;

    public IReadOnlyList<string>? Providers()
    {
        _locationManager = (LocationManager?)GetSystemService(LocationService);
        return _locationManager is null ? null : [.. _locationManager.GetProviders(false) ?? []];
    }

    public void RemoveUpdates() => _locationManager?.RemoveUpdates(this);

    public void RequestUpdates(ProviderRequest request) =>
        _locationManager?.RequestLocationUpdates(request.Provider, (long)request.MinTime.TotalMilliseconds,
            request.MinDistanceMeters, this, Looper.MainLooper);

    public LocationReading? LastKnown(string provider) =>
        _locationManager?.GetLastKnownLocation(provider) is { } known ? ToReading(known) : null;

    public bool IsProviderEnabled(string provider) => _locationManager?.IsProviderEnabled(provider) ?? false;

    public void RequestSingleFix(string provider, TimeSpan timeout, Action<LocationReading?> done)
    {
        var manager = _locationManager ?? throw new InvalidOperationException("Sin LocationManager");
        var handler = new Handler(Looper.MainLooper!);
        var ms = (long)timeout.TotalMilliseconds;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            var cancel = new CancellationSignal();
            manager.GetCurrentLocation(provider, cancel, MainExecutor!, new FreshFixConsumer(done));
            handler.PostDelayed(() => cancel.Cancel(), ms);
        }
        else
        {
            var once = new FreshFixListener(done);
#pragma warning disable CS0618, CA1422 // requestSingleUpdate: obsoleto en Android 11, aquí solo para 7-10.
            manager.RequestSingleUpdate(provider, once, Looper.MainLooper);
#pragma warning restore CS0618, CA1422
            handler.PostDelayed(() =>
            {
                try { manager.RemoveUpdates(once); }
                catch (Exception) { /* Ya entregada o sin permiso: nada que quitar. */ }
                done(null);
            }, ms);
        }
    }

    /// <summary>La lectura suelta del latido (Android 11+).</summary>
    private sealed class FreshFixConsumer(Action<LocationReading?> done) : Java.Lang.Object, Java.Util.Functions.IConsumer
    {
        public void Accept(Java.Lang.Object? value) => done(value is AndroidLocation location ? ToReading(location) : null);
    }

    /// <summary>La lectura suelta del latido (Android 7-10).</summary>
    private sealed class FreshFixListener(Action<LocationReading?> done) : Java.Lang.Object, ILocationListener
    {
        public void OnLocationChanged(AndroidLocation location) => done(ToReading(location));

        public void OnProviderDisabled(string provider) { }

        public void OnProviderEnabled(string provider) { }

        public void OnStatusChanged(string? provider, [global::Android.Runtime.GeneratedEnum] Availability status, Bundle? extras) { }
    }

    public bool MotionAvailable => _motion.Available;

    public DateTimeOffset? LastMotion => _motion.LastMotion;

    public void StartMotion(Action<DateTimeOffset> moved)
    {
        if (_moved is not null)
            _motion.Moved -= _moved;
        _moved = moved;
        _motion.Moved += moved;
        _motion.Start();
    }

    public void StopMotion()
    {
        if (_moved is not null)
            _motion.Moved -= _moved;
        _moved = null;
        _motion.Stop();
    }

    private AlarmManager? Alarms => GetSystemService(AlarmService) as AlarmManager;

    private static long ElapsedIn(TimeSpan wait) => SystemClock.ElapsedRealtime() + (long)wait.TotalMilliseconds;

    /// <summary>Con el mismo oyente, la nueva sustituye a la anterior.</summary>
    public void SetStillAlarm(TimeSpan wait) =>
        Alarms?.Set(AlarmType.ElapsedRealtimeWakeup, ElapsedIn(wait), "FamilyTogether:still", this, null);

    public void CancelStillAlarm() => Alarms?.Cancel(this);

    public void SetHeartbeatAlarm(TimeSpan wait) => SetIdleAlarm(HeartbeatIntent(), wait);

    public void CancelHeartbeatAlarm() => CancelIdleAlarm(HeartbeatIntent());

    public void SetRetryAlarm(TimeSpan wait) => SetIdleAlarm(RetryIntent(), wait);

    public void CancelRetryAlarm() => CancelIdleAlarm(RetryIntent());

    private void SetIdleAlarm(PendingIntent? pending, TimeSpan wait)
    {
        if (pending is not null)
            Alarms?.SetAndAllowWhileIdle(AlarmType.ElapsedRealtimeWakeup, ElapsedIn(wait), pending);
    }

    private void CancelIdleAlarm(PendingIntent? pending)
    {
        if (pending is not null)
            Alarms?.Cancel(pending);
    }

    private PendingIntent? HeartbeatIntent() =>
        PendingIntent.GetBroadcast(this, HeartbeatRequestCode, new Intent(this, typeof(HeartbeatReceiver)),
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

    private PendingIntent? RetryIntent()
    {
        var intent = new Intent(this, typeof(HeartbeatReceiver));
        intent.SetAction(RetryAction);
        return PendingIntent.GetBroadcast(this, RetryRequestCode, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }

    public bool WatchNetwork(Action available)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(24) || GetSystemService(ConnectivityService) is not ConnectivityManager connectivity)
            return false;
        var watcher = new NetworkWatcher(available);
        connectivity.RegisterDefaultNetworkCallback(watcher);
        _network = watcher;
        return true;
    }

    public void StopWatchingNetwork()
    {
        var watcher = _network;
        _network = null;
        if (watcher is not null && GetSystemService(ConnectivityService) is ConnectivityManager connectivity)
            connectivity.UnregisterNetworkCallback(watcher);
    }

    private sealed class NetworkWatcher(Action available) : ConnectivityManager.NetworkCallback
    {
        public override void OnAvailable(Network network) => available();
    }

    public IWakeLock? NewWakeLock()
    {
        var power = (PowerManager?)GetSystemService(PowerService);
        var wakeLock = power?.NewWakeLock(WakeLockFlags.Partial, "FamilyTogether:location");
        if (wakeLock is null)
            return null;
        wakeLock.SetReferenceCounted(false);
        return new CpuLock(wakeLock);
    }

    private sealed class CpuLock(PowerManager.WakeLock wakeLock) : IWakeLock
    {
        public bool IsHeld => wakeLock.IsHeld;

        public void Acquire(long timeoutMs) => wakeLock.Acquire(timeoutMs);

        public void Release() => wakeLock.Release();
    }

    public BackgroundLimits ReadBackgroundLimits() => BackgroundLimits.Read(this);

    public bool PushConfigured => new PushService().IsConfigured;

    public T? Get<T>() where T : class => PlatformServiceLocator.Get<T>();

    public INotifier FallbackNotifier() => new Notifier();

    public double DistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        var results = new float[1];
        AndroidLocation.DistanceBetween(lat1, lon1, lat2, lon2, results);
        return results[0];
    }

    public int? BatteryLevel() =>
        ((BatteryManager?)GetSystemService(BatteryService))?.GetIntProperty((int)BatteryProperty.Capacity);

    public bool? HasInternet()
    {
        if (GetSystemService(ConnectivityService) is not ConnectivityManager connectivity)
            return null;

        if (OperatingSystem.IsAndroidVersionAtLeast(23))
        {
            var network = connectivity.ActiveNetwork;
            var caps = network is null ? null : connectivity.GetNetworkCapabilities(network);
            return caps?.HasCapability(NetCapability.Internet) == true;
        }

#pragma warning disable CA1422 // Solo para Android anterior a 6.
        return connectivity.ActiveNetworkInfo?.IsConnected == true;
#pragma warning restore CA1422
    }
}
