namespace FamilyTogether.Mobile.Services.Native;

/// <summary>
/// Lo que el servicio de ubicación necesita del sistema (Android): cada miembro es la llamada nativa
/// tal cual, sin decidir nada, y puede lanzar; quien decide qué pedir, cuándo y qué hacer si falla
/// es <see cref="SharingService"/>. Lo implementa <c>LocationSharingForegroundService</c>.
/// </summary>
public interface ISharingSystem
{
    /// <summary>Hay red con salida a internet, o <c>null</c> si no hay forma de saberlo.</summary>
    bool? HasInternet();

    /// <summary>Batería que da el sistema (puede venir fuera de 0-100), o <c>null</c> sin gestor.</summary>
    int? BatteryLevel();

    /// <summary>Distancia en metros entre dos puntos (la del sistema, sobre el elipsoide).</summary>
    double DistanceMeters(double lat1, double lon1, double lat2, double lon2);

    /// <summary>FCM está configurado: los avisos llegan por push.</summary>
    bool PushConfigured { get; }

    /// <summary>Un servicio del contenedor de MAUI, o <c>null</c> si no está.</summary>
    T? Get<T>() where T : class;

    /// <summary>Los avisos del sistema si el contenedor no los da.</summary>
    INotifier FallbackNotifier();

    /// <summary>La excepción es la de falta de permiso de ubicación (<c>Java.Lang.SecurityException</c>).</summary>
    bool IsPermissionError(Exception ex);

    /// <summary>Los proveedores del sistema, o <c>null</c> si no hay <c>LocationManager</c>.</summary>
    IReadOnlyList<string>? Providers();

    /// <summary>Quita todas las peticiones de posiciones del servicio.</summary>
    void RemoveUpdates();

    /// <summary><c>requestLocationUpdates</c> con esa petición, entregando en el hilo principal.</summary>
    void RequestUpdates(ProviderRequest request);

    /// <summary>La última posición conocida de ese proveedor, o <c>null</c>.</summary>
    LocationReading? LastKnown(string provider);

    bool IsProviderEnabled(string provider);

    /// <summary>
    /// Pide una lectura suelta a ese proveedor con tiempo máximo. <paramref name="done"/> recibe la
    /// lectura o, si no llega a tiempo, <c>null</c> (puede llamarse más de una vez: vale la primera).
    /// </summary>
    void RequestSingleFix(string provider, TimeSpan timeout, Action<LocationReading?> done);

    /// <summary>El sensor de movimiento significativo está armado.</summary>
    bool MotionAvailable { get; }

    /// <summary>Último disparo del sensor de movimiento.</summary>
    DateTimeOffset? LastMotion { get; }

    /// <summary>Arma el sensor de movimiento significativo (sustituye al aviso de antes).</summary>
    void StartMotion(Action<DateTimeOffset> moved);

    void StopMotion();

    /// <summary>Alarma inexacta que despierta (sin «AllowWhileIdle») para ver si ya está quieto.</summary>
    void SetStillAlarm(TimeSpan wait);

    void CancelStillAlarm();

    /// <summary>Alarma inexacta con «AllowWhileIdle» del latido (sustituye a la anterior).</summary>
    void SetHeartbeatAlarm(TimeSpan wait);

    void CancelHeartbeatAlarm();

    /// <summary>Alarma inexacta con «AllowWhileIdle» del reintento de lo pendiente (sustituye a la anterior).</summary>
    void SetRetryAlarm(TimeSpan wait);

    void CancelRetryAlarm();

    /// <summary>Vigila la red por defecto; falso si este Android no puede (antes de la 7).</summary>
    bool WatchNetwork(Action available);

    void StopWatchingNetwork();

    /// <summary>Un bloqueo parcial de CPU sin cuenta de referencias, o <c>null</c> sin gestor de energía.</summary>
    IWakeLock? NewWakeLock();

    /// <summary>Lo que Android o el fabricante hacen con la app en segundo plano.</summary>
    BackgroundLimits ReadBackgroundLimits();

    /// <summary>Para el servicio (<c>Service.StopSelf</c>).</summary>
    void StopSelf();
}

/// <summary>El bloqueo de CPU del sistema (<c>PowerManager.WakeLock</c>).</summary>
public interface IWakeLock
{
    bool IsHeld { get; }

    void Acquire(long timeoutMs);

    void Release();
}

/// <summary>
/// La lógica del servicio de ubicación en primer plano (ARQUITECTURA §8), sin Android: qué se pide al
/// sistema en cada modo de <see cref="LocationPlan"/>, la alarma de «quieto», el latido, el reintento
/// de lo pendiente, la vuelta de la red, la lectura suelta y la cuenta del bloqueo de CPU. El
/// servicio nativo (<c>LocationSharingForegroundService</c>) solo le da el sistema
/// (<see cref="ISharingSystem"/>) y le pasa lo que llega; qué se hace con cada lectura está en
/// <see cref="SharingEngine"/>.
/// </summary>
/// <remarks>Ver el resumen de <c>LocationSharingForegroundService</c> para el porqué de cada alarma.</remarks>
public sealed class SharingService : ISharingDevice
{
    /// <summary>Cada cuánto se reintenta lo pendiente y se consultan los eventos (ARQUITECTURA §7).</summary>
    public static readonly TimeSpan CycleEvery = TimeSpan.FromSeconds(60);

    /// <summary>Tiempo máximo que se retiene la CPU por cada trabajo.</summary>
    public const long WakeLockTimeoutMs = 60_000;

    /// <summary>Margen tras el momento de pasar a quieto (y espera mínima) de la alarma de «quieto».</summary>
    public static readonly TimeSpan StillCheckMargin = TimeSpan.FromSeconds(5);

    /// <summary>Espera mínima de la alarma del latido.</summary>
    public static readonly TimeSpan MinHeartbeatWait = TimeSpan.FromSeconds(30);

    private readonly ISharingSystem _system;
    private readonly object _requestLock = new();
    private readonly object _wakeLockGate = new();
    private IWakeLock? _wakeLock;
    private int _wakeLockHolders;
    private IReadOnlyList<string>? _available;
    private bool _listening;
    private bool _watchingNetwork;
    private Timer? _timer;
    private readonly object _retryGate = new();
    private DateTimeOffset? _retryDue;
    private DateTimeOffset _retryLatest;

    public SharingService(ISharingSystem system)
    {
        _system = system;
        Engine = new SharingEngine(this);
    }

    /// <summary>Lo que se hace con cada lectura y el ciclo de 60 s.</summary>
    public SharingEngine Engine { get; }

    /// <summary>Verdadero mientras el servicio está vivo y en primer plano.</summary>
    public bool Running { get; private set; }

    /// <summary>Hay alguna petición de posiciones registrada.</summary>
    public bool Listening => _listening;

    /// <summary>Primera vuelta del ciclo tras arrancar: recoge lo que quedara pendiente de antes.</summary>
    public TimeSpan FirstCycleAfter { get; init; } = TimeSpan.FromSeconds(5);

    // ==================================================================================
    //  Arranque y parada
    // ==================================================================================

    /// <summary>
    /// Tras ponerse en primer plano: falso si el usuario ya lo había desactivado (servicio recreado
    /// por Android, Sticky con intent nulo) y hay que pararlo.
    /// </summary>
    public bool ShouldRun()
    {
        if (SharingState.Enabled)
            return true;

        NativeLog.Info("Servicio recreado con la compartición desactivada: se para.");
        return false;
    }

    /// <summary>
    /// <c>OnStartCommand</c>: lo primero, siempre, ponerse en primer plano (tras
    /// <c>StartForegroundService</c> hay pocos segundos o Android cierra el proceso); después, si el
    /// usuario ya lo había desactivado, se para. Falso = parado (NotSticky); verdadero = en marcha
    /// (Sticky: si Android mata el proceso por memoria, lo recrea y se sigue compartiendo).
    /// </summary>
    /// <param name="starting">Justo antes de arrancar (el servicio se anota como vivo).</param>
    public bool StartCommand(Func<bool> startInForeground, Action stopSelf, Action starting)
    {
        if (!startInForeground() || !ShouldRun())
        {
            stopSelf();
            return false;
        }

        starting();
        Start();
        return true;
    }

    /// <summary><c>OnDestroy</c>: lo quita todo y la notificación fija; un fallo queda en el registro.</summary>
    public void Destroy(Action stopForeground)
    {
        try
        {
            Stop();
            stopForeground();
        }
        catch (Exception ex)
        {
            NativeLog.Warn("Error al cerrar el servicio de ubicación.", ex);
        }
    }

    /// <summary>
    /// Arranca el servicio (<c>StartForegroundService</c>); falso si Android no deja
    /// (<c>ForegroundServiceStartNotAllowedException</c>, Android 12+, con la app detrás y sin
    /// exención): se reintentará al abrir la app.
    /// </summary>
    public static bool TryStartService(Action start)
    {
        try
        {
            start();
            return true;
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo arrancar el servicio de ubicación.", ex);
            return false;
        }
    }

    public static void TryStopService(Action stop)
    {
        try
        {
            stop();
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo parar el servicio de ubicación.", ex);
        }
    }

    public void Start()
    {
        Running = true;
        Engine.Running = true;
        StartListening();
        StartCycle();
        ScheduleHeartbeat();
        WatchNetwork();
        LogBackgroundLimits();
    }

    /// <summary>Lo quita todo. Puede lanzar: el servicio lo registra.</summary>
    public void Stop()
    {
        Running = false;
        Engine.Running = false;
        _timer?.Dispose();
        _timer = null;
        CancelStillCheck();
        CancelAlarm(_system.CancelHeartbeatAlarm);
        CancelAlarm(_system.CancelRetryAlarm);
        lock (_retryGate)
            _retryDue = null;
        StopWatchingNetwork();
        StopListening();
        ReleaseWakeLock();
    }

    // ==================================================================================
    //  Escucha de la ubicación
    // ==================================================================================

    private void StartListening()
    {
        if (_listening)
            return;

        try
        {
            _available = _system.Providers();
            if (_available is null)
            {
                NativeLog.Warn("Sin LocationManager: no se puede compartir la ubicación.");
                return;
            }

            // Se arranca moviéndose: la primera posición buena sale con el GPS (SC-002); si en 5 min
            // nada dice que se mueve, LocationPlan lo pasa a quieto y se apaga el GPS.
            Engine.BeginTracking(DateTimeOffset.UtcNow);
            Register(TrackingMode.Moving);

            if (!_listening)
                NativeLog.Warn("Ni GPS ni red disponibles en este dispositivo.");
            else
            {
                _system.StartMotion(OnMoved);
                ScheduleStillCheck();
            }
        }
        catch (Exception ex) when (_system.IsPermissionError(ex))
        {
            // Permiso retirado desde Ajustes: sin ubicación no hay nada que hacer.
            StopForMissingPermission(ex);
        }
        catch (Exception ex)
        {
            NativeLog.Error("No se pudo empezar a escuchar la ubicación.", ex);
        }
    }

    private void StopListening()
    {
        if (!_listening)
            return;

        _system.StopMotion();
        Engine.ClearStillReadings();
        try
        {
            _system.RemoveUpdates();
        }
        catch (Exception)
        {
            // Permiso retirado mientras tanto: no hay nada que quitar.
        }

        _listening = false;
    }

    private void StopForMissingPermission(Exception ex)
    {
        NativeLog.Warn("Servicio sin permiso de ubicación; se para.", ex);
        SharingState.Enabled = false;
        _system.StopSelf();
    }

    /// <summary>
    /// Pide al sistema lo del modo (<see cref="LocationPlan.Requests"/>), quitando antes lo de antes.
    /// Se registra aunque el proveedor esté apagado: si el usuario lo enciende después, Android
    /// empieza a entregar sin tener que reiniciar el servicio.
    /// </summary>
    private void Register(TrackingMode mode)
    {
        lock (_requestLock)
        {
            if (_available is null)
                return;

            _system.RemoveUpdates();
            var any = false;
            foreach (var request in LocationPlan.Requests(mode, [.. _available]))
            {
                _system.RequestUpdates(request);
                any = true;
            }

            _listening = any;
        }
    }

    public void ApplyTracking(TrackingMode mode)
    {
        if (!Running)
            return;

        try
        {
            Register(mode);
        }
        catch (Exception ex) when (_system.IsPermissionError(ex))
        {
            StopForMissingPermission(ex);
            return;
        }

        if (mode == TrackingMode.Moving)
            ScheduleStillCheck();
        else
            CancelStillCheck();
    }

    public void Deliver(LocationReading reading) => RunAwake(() => Engine.ProcessReadingAsync(reading));

    public void ProviderChanged(string provider, bool enabled) =>
        NativeLog.Info($"Proveedor de ubicación {(enabled ? "encendido" : "apagado")}: {provider}");

    /// <summary>El sensor ha saltado: lo de antes puede ser el principio del recorrido.</summary>
    private void OnMoved(DateTimeOffset at)
    {
        // Lo primero, encender el GPS si estaba quieto (el aviso del sensor ya llega con retraso).
        Engine.UpdateTracking(at);
        RunAwake(() => Engine.PromoteStillReadingsAsync(at));
    }

    // ==================================================================================
    //  Comprobación de «quieto» (alarma que despierta)
    // ==================================================================================

    /// <summary>
    /// Programa una alarma para cuando el móvil pasaría a quieto. Sin sensor de movimiento no hay
    /// paso a quieto: no se programa.
    /// </summary>
    private void ScheduleStillCheck()
    {
        try
        {
            if (!_system.MotionAvailable)
                return;

            var wait = Engine.StillAt - DateTimeOffset.UtcNow + StillCheckMargin;
            if (wait < StillCheckMargin)
                wait = StillCheckMargin;

            _system.SetStillAlarm(wait);
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo programar la comprobación de móvil quieto.", ex);
        }
    }

    private void CancelStillCheck() => CancelAlarm(_system.CancelStillAlarm);

    private static void CancelAlarm(Action cancel)
    {
        try
        {
            cancel();
        }
        catch (Exception)
        {
            // Nada que cancelar.
        }
    }

    /// <summary>
    /// El sensor de movimiento se ha vuelto a armar con el servicio en marcha (el extra de depuración
    /// que lo finge): la comprobación de «quieto» y el modo, según el sensor de ahora.
    /// </summary>
    public void MotionRearmed()
    {
        if (!Running)
            return;

        ScheduleStillCheck();
        Engine.UpdateTracking(DateTimeOffset.UtcNow);
    }

    /// <summary>La alarma: si sigue moviéndose (otro aviso o velocidad), se vuelve a programar.</summary>
    public void OnStillAlarm()
    {
        if (!Running)
            return;

        if (Engine.UpdateTracking(DateTimeOffset.UtcNow) == TrackingMode.Moving)
            ScheduleStillCheck();
    }

    // ==================================================================================
    //  Latido de cada hora y lectura suelta
    // ==================================================================================

    /// <summary>Programa la alarma del latido para <see cref="SharingEngine.NextHeartbeatCheck"/>.</summary>
    private void ScheduleHeartbeat()
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var wait = Engine.NextHeartbeatCheck(now) - now;
            if (wait < MinHeartbeatWait)
                wait = MinHeartbeatWait;

            _system.SetHeartbeatAlarm(wait);
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo programar el latido de la posición.", ex);
        }
    }

    /// <summary>La alarma del latido: mira si toca y la reprograma.</summary>
    public void OnHeartbeatAlarm()
    {
        if (!Running)
            return;

        Engine.CheckHeartbeat(DateTimeOffset.UtcNow);
        ScheduleHeartbeat();
    }

    /// <summary>
    /// Pide una lectura suelta (<see cref="LocationPlan.FreshFixProvider"/>), con tiempo máximo
    /// <see cref="LocationPlan.FreshFixTimeout"/>. Antes mira la última conocida de cada proveedor:
    /// si es reciente (de otra app, por ejemplo), vale y no se enciende nada.
    /// </summary>
    public void RequestFreshFix()
    {
        var available = _available;
        if (available is null || !Running)
            return;

        try
        {
            AcquireWakeLock();

            // Una reciente ya calculada por el sistema: gratis.
            var now = DateTimeOffset.UtcNow;
            LocationReading? recent = null;
            foreach (var provider in available)
            {
                var known = _system.LastKnown(provider);
                if (known is null || now - known.At > SharingEngine.MaxReadingAge)
                    continue;
                if (recent is null || known.At > recent.At)
                    recent = known;
            }
            if (recent is not null)
            {
                Deliver(recent);
                ReleaseWakeLock();
                return;
            }

            var enabled = available.Where(p =>
            {
                try { return _system.IsProviderEnabled(p); }
                catch { return false; }
            }).ToList();
            var chosen = LocationPlan.FreshFixProvider(enabled);
            if (chosen is null)
            {
                NativeLog.Warn("Latido: ni la red ni el GPS están encendidos; no se puede pedir una lectura.");
                ReleaseWakeLock();
                return;
            }

            var finished = 0;
            _system.RequestSingleFix(chosen, LocationPlan.FreshFixTimeout, reading =>
            {
                if (Interlocked.Exchange(ref finished, 1) != 0)
                    return;
                if (reading is not null)
                    Deliver(reading);
                else
                    NativeLog.Info("Latido: no ha llegado ninguna lectura a tiempo; se reintentará.");
                // El bloqueo de RequestFreshFix (Deliver coge el suyo para el envío).
                ReleaseWakeLock();
            });
        }
        catch (Exception ex) when (_system.IsPermissionError(ex))
        {
            NativeLog.Warn("Latido: sin permiso de ubicación.", ex);
            ReleaseWakeLock();
        }
        catch (Exception ex)
        {
            NativeLog.Error("Latido: no se pudo pedir una lectura.", ex);
            ReleaseWakeLock();
        }
    }

    // ==================================================================================
    //  Reintento de lo pendiente y vuelta de la red
    // ==================================================================================

    /// <summary>
    /// Alarma para reintentar lo que no salió (<see cref="SharingEngine.RetryPendingAfter"/>). Si ya hay
    /// una que salta antes, se deja: cada lectura o vuelta del ciclo con algo pendiente la pide otra
    /// vez y, como la nueva sustituye a la anterior, sin red (15 min) el reintento se iba aplazando
    /// y no llegaba a saltar nunca (visto el 2026-12-06 en MuMu sin red: 18 min sin reintento).
    /// </summary>
    public void ScheduleRetry(TimeSpan after)
    {
        try
        {
            if (!Running)
                return;

            // La alarma es inexacta: Android puede darla hasta un 75 % del plazo más tarde. Mientras
            // no haya saltado (y como mucho el doble del plazo, por si se perdiera), cuenta como pendiente.
            var now = DateTimeOffset.UtcNow;
            var due = now + after;
            lock (_retryGate)
            {
                if (_retryDue is { } scheduled && _retryLatest > now && scheduled <= due)
                    return;
                _retryDue = due;
                _retryLatest = now + after + after;
            }

            _system.SetRetryAlarm(after);
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo programar el reintento de lo pendiente.", ex);
        }
    }

    /// <summary>La alarma de reintento: una vuelta del ciclo, despierta.</summary>
    public void OnRetryAlarm()
    {
        if (!Running)
            return;

        lock (_retryGate)
            _retryDue = null;
        NativeLog.Info("Reintento de lo que quedó sin enviar.");
        RunAwake(Engine.RunCycleAsync);
    }

    /// <summary>
    /// En cuanto Android avisa de que hay red (al salir de Doze, al pasar de wifi a datos, al volver
    /// la cobertura), se envía lo pendiente sin esperar a la alarma de reintento.
    /// </summary>
    private void WatchNetwork()
    {
        if (_watchingNetwork)
            return;

        try
        {
            _watchingNetwork = _system.WatchNetwork(OnNetworkAvailable);
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo vigilar la red; lo pendiente se reintentará con la alarma.", ex);
        }
    }

    private void StopWatchingNetwork()
    {
        if (!_watchingNetwork)
            return;
        _watchingNetwork = false;
        try
        {
            _system.StopWatchingNetwork();
        }
        catch (Exception)
        {
            // Ya quitado.
        }
    }

    private void OnNetworkAvailable()
    {
        if (Running)
            RunAwake(FlushIfPendingAsync);
    }

    /// <summary>Si hay algo pendiente, una vuelta del ciclo (si no, nada: la red va y viene a menudo).</summary>
    private async Task FlushIfPendingAsync()
    {
        try
        {
            if (await Engine.HasPendingAsync().ConfigureAwait(false))
            {
                NativeLog.Info("Ha vuelto la red: se envía lo pendiente.");
                await Engine.RunCycleAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo enviar lo pendiente al volver la red.", ex);
        }
    }

    /// <summary>
    /// Deja en el registro lo que puede cortar la posición con la pantalla apagada
    /// (<see cref="BackgroundLimits"/>).
    /// </summary>
    private void LogBackgroundLimits()
    {
        try
        {
            var limits = _system.ReadBackgroundLimits();
            if (limits.BackgroundRestricted)
                NativeLog.Warn("La app está restringida en segundo plano: Android puede cortar la ubicación con la pantalla apagada (Batería de la app › Sin restricciones).");
            if (limits.LocationOffWhenScreenOff)
                NativeLog.Warn("El ahorro de batería está activo y apaga la ubicación (o el GPS) con la pantalla apagada.");
            if (!limits.IgnoringBatteryOptimizations)
                NativeLog.Info("La app no está excluida de la optimización de batería.");
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudieron leer los límites de segundo plano.", ex);
        }
    }

    // ==================================================================================
    //  Ciclo de 60 s y trabajo con la CPU cogida
    // ==================================================================================

    private void StartCycle()
    {
        if (_timer is not null)
            return;

        _timer = new Timer(_ => RunAwake(Engine.RunCycleAsync), null, FirstCycleAfter, CycleEvery);
    }

    /// <summary>
    /// Pasa un trabajo a otro hilo con la CPU cogida desde ya (pantalla apagada: el sistema solo
    /// garantiza que está despierta mientras dura la llamada que entrega la posición, el
    /// movimiento o la alarma) hasta que termina.
    /// </summary>
    private void RunAwake(Func<Task> work)
    {
        AcquireWakeLock();
        _ = Task.Run(async () =>
        {
            try { await work().ConfigureAwait(false); }
            finally { ReleaseWakeLock(); }
        });
    }

    /// <summary>
    /// Coge la CPU. Lleva la cuenta: con varios trabajos a la vez (una posición mientras corre el
    /// ciclo), el bloqueo no se suelta hasta que acaba el último. Cada vez renueva el tiempo máximo
    /// (<see cref="WakeLockTimeoutMs"/>), que es el seguro si algo no lo soltara.
    /// </summary>
    public void AcquireWakeLock()
    {
        try
        {
            lock (_wakeLockGate)
            {
                _wakeLock ??= _system.NewWakeLock();

                // Caducado por tiempo con trabajos aún contados: la cuenta empieza de nuevo.
                if (_wakeLock is { IsHeld: false })
                    _wakeLockHolders = 0;
                _wakeLockHolders++;
                _wakeLock?.Acquire(WakeLockTimeoutMs);
            }
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo coger el bloqueo de CPU.", ex);
        }
    }

    public void ReleaseWakeLock()
    {
        try
        {
            lock (_wakeLockGate)
            {
                if (_wakeLockHolders > 0)
                    _wakeLockHolders--;
                if (_wakeLockHolders == 0 && _wakeLock is { IsHeld: true })
                    _wakeLock.Release();
            }
        }
        catch
        {
            // Ya caducado: no hay nada que soltar.
        }
    }

    // ==================================================================================
    //  Lo que pide el motor (ISharingDevice)
    // ==================================================================================

    public bool MotionAvailable => _system.MotionAvailable;

    public DateTimeOffset? LastMotion => _system.LastMotion;

    public bool PushConfigured => _system.PushConfigured;

    public T? Get<T>() where T : class => _system.Get<T>();

    public INotifier FallbackNotifier() => _system.FallbackNotifier();

    public double DistanceMeters(double lat1, double lon1, double lat2, double lon2) =>
        _system.DistanceMeters(lat1, lon1, lat2, lon2);

    public int ReadBattery()
    {
        try
        {
            var level = _system.BatteryLevel() ?? -1;
            return level is >= 0 and <= 100 ? level : -1;
        }
        catch
        {
            return -1;
        }
    }

    public bool IsOnline()
    {
        try
        {
            // Sin forma de saberlo: se intenta y, si falla, a la cola.
            return _system.HasInternet() ?? true;
        }
        catch
        {
            return true;
        }
    }
}
