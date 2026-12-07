using FamilyTogether.Mobile.Services;
using FamilyTogether.Mobile.Services.Native;
using Microsoft.Extensions.DependencyInjection;

namespace FamilyTogether.Core.Tests.Ui;

/// <summary>El sistema de Android para el servicio de ubicación, a mano: apunta lo que se le pide.</summary>
internal sealed class FakeSystem(IServiceProvider services) : ISharingSystem
{
    public List<string> Calls { get; } = [];
    public IReadOnlyList<string>? ProviderList { get; set; } = ["gps", "network", "passive"];
    public List<ProviderRequest> Requested { get; } = [];
    public Dictionary<string, LocationReading> Known { get; } = [];
    public HashSet<string> Enabled { get; } = ["gps", "network"];
    public Exception? ProvidersThrow { get; set; }
    public Exception? RequestThrows { get; set; }
    public Exception? LastKnownThrows { get; set; }
    public bool EnabledThrows { get; set; }
    public bool AlarmsThrow { get; set; }
    public bool CancelThrows { get; set; }
    public bool RemoveThrows { get; set; }
    public bool NetworkThrows { get; set; }
    public bool CanWatchNetwork { get; set; } = true;
    public bool LimitsThrow { get; set; }
    public BackgroundLimits Limits { get; set; } = new(true, false, false);
    public bool? Internet { get; set; } = true;
    public bool InternetThrows { get; set; }
    public int? Battery { get; set; } = 50;
    public bool BatteryThrows { get; set; }
    public bool MotionAvailable { get; set; } = true;
    public DateTimeOffset? LastMotion { get; set; }
    public Action<DateTimeOffset>? Moved { get; private set; }
    public Action? NetworkAvailable { get; private set; }
    public (string Provider, TimeSpan Timeout, Action<LocationReading?> Done)? SingleFix { get; private set; }
    public TimeSpan? StillAlarm { get; private set; }
    public TimeSpan? HeartbeatAlarm { get; private set; }
    public TimeSpan? RetryAlarm { get; private set; }
    public FakeLock? Lock { get; set; } = new();
    public int Stops { get; private set; }

    public bool? HasInternet() => InternetThrows ? throw new InvalidOperationException("red") : Internet;
    public int? BatteryLevel() => BatteryThrows ? throw new InvalidOperationException("bateria") : Battery;
    public double DistanceMeters(double lat1, double lon1, double lat2, double lon2) =>
        new FakeDevice(services).DistanceMeters(lat1, lon1, lat2, lon2);
    public bool PushConfigured => true;
    public bool GetThrows { get; set; }
    public T? Get<T>() where T : class => GetThrows ? throw new InvalidOperationException("contenedor") : services.GetService<T>();
    public FakeNotifier Fallback { get; } = new();
    public INotifier FallbackNotifier() => Fallback;
    public bool IsPermissionError(Exception ex) => ex is UnauthorizedAccessException;

    public IReadOnlyList<string>? Providers() => ProvidersThrow is { } ex ? throw ex : ProviderList;

    public void RemoveUpdates()
    {
        if (RemoveThrows)
            throw new InvalidOperationException("quitar");
        Calls.Add("remove");
        Requested.Clear();
    }

    public void RequestUpdates(ProviderRequest request)
    {
        if (RequestThrows is { } ex)
            throw ex;
        Requested.Add(request);
    }

    public LocationReading? LastKnown(string provider) =>
        LastKnownThrows is { } ex ? throw ex : Known.GetValueOrDefault(provider);

    public bool IsProviderEnabled(string provider) =>
        EnabledThrows && provider == "network" ? throw new InvalidOperationException("proveedor") : Enabled.Contains(provider);

    public void RequestSingleFix(string provider, TimeSpan timeout, Action<LocationReading?> done) =>
        SingleFix = (provider, timeout, done);

    public void StartMotion(Action<DateTimeOffset> moved) { Moved = moved; Calls.Add("motion+"); }
    public void StopMotion() { Moved = null; Calls.Add("motion-"); }

    private void Alarm() { if (AlarmsThrow) throw new InvalidOperationException("alarma"); }
    private void Cancel(string what) { if (CancelThrows) throw new InvalidOperationException("cancelar"); Calls.Add(what); }

    public void SetStillAlarm(TimeSpan wait) { Alarm(); StillAlarm = wait; }
    public void CancelStillAlarm() { Cancel("still-"); StillAlarm = null; }
    public void SetHeartbeatAlarm(TimeSpan wait) { Alarm(); HeartbeatAlarm = wait; }
    public void CancelHeartbeatAlarm() => Cancel("heartbeat-");
    public void SetRetryAlarm(TimeSpan wait) { Alarm(); RetryAlarm = wait; }
    public void CancelRetryAlarm() => Cancel("retry-");

    public bool WatchNetwork(Action available)
    {
        if (NetworkThrows)
            throw new InvalidOperationException("red");
        if (!CanWatchNetwork)
            return false;
        NetworkAvailable = available;
        return true;
    }

    public bool StopNetworkThrows { get; set; }

    public void StopWatchingNetwork()
    {
        Calls.Add("network-");
        if (StopNetworkThrows)
            throw new InvalidOperationException("red");
    }

    public IWakeLock? NewWakeLock() => Lock;

    public BackgroundLimits ReadBackgroundLimits() => LimitsThrow ? throw new InvalidOperationException("limites") : Limits;

    public void StopSelf() => Stops++;
}

internal sealed class FakeLock : IWakeLock
{
    public bool IsHeld { get; set; }
    public int Acquires { get; private set; }
    public int Releases { get; private set; }
    public bool Throws { get; set; }

    public void Acquire(long timeoutMs)
    {
        if (Throws)
            throw new InvalidOperationException("bloqueo");
        Assert.Equal(SharingService.WakeLockTimeoutMs, timeoutMs);
        Acquires++;
        IsHeld = true;
    }

    public bool ReleaseThrows { get; set; }

    public void Release()
    {
        Releases++;
        if (ReleaseThrows)
            throw new InvalidOperationException("caducado");
        IsHeld = false;
    }
}

/// <summary>
/// La lógica del servicio de ubicación sacada de Platforms\Android (<see cref="SharingService"/>) y
/// la de los avisos (<see cref="NotificationPlan"/>).
/// </summary>
public class SharingServiceTests : IDisposable
{
    private readonly MemoryStore _store = new();
    private readonly AppHost _host = new();
    private readonly List<string> _log = [];

    public SharingServiceTests()
    {
        SharingState.Store = () => _store;
        SharingState.Reset();
        SharingState.Enabled = true;
        SharingEngine.LastFix = null;
        NativeLog.Logcat = (level, line) => { lock (_log) _log.Add($"{level} {line}"); };
    }

    public void Dispose()
    {
        SharingState.Store = () => null;
        SharingState.Reset();
        NativeLog.Logcat = null;
        _host.Dispose();
    }

    private (SharingService Service, FakeSystem System) Service(Action<FakeSystem>? setup = null)
    {
        var system = new FakeSystem(_host.Services);
        setup?.Invoke(system);
        return (new SharingService(system) { FirstCycleAfter = Timeout.InfiniteTimeSpan }, system);
    }

    private bool Logged(string text)
    {
        lock (_log) return _log.Any(l => l.Contains(text, StringComparison.Ordinal));
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
            await Task.Delay(20);
        Assert.True(done());
    }

    private static LocationReading Reading(string provider, DateTimeOffset at) => new(provider, 40, -3, 8, null, at);

    // -----------------------------------------------------------------------
    // Arranque y parada
    // -----------------------------------------------------------------------

    [Fact]
    public void SoloArrancaSiLaComparticionSigueActivada()
    {
        var (service, _) = Service();
        Assert.True(service.ShouldRun());

        SharingState.Enabled = false;
        Assert.False(service.ShouldRun());
        Assert.True(Logged("compartición desactivada"));
    }

    [Fact]
    public void Arrancar_PideGpsYRedMoviendoseYProgramaLasAlarmas()
    {
        var (service, system) = Service();
        service.Start();

        Assert.True(service.Running);
        Assert.True(service.Engine.Running);
        Assert.True(service.Listening);
        Assert.Equal(new[] { "gps", "network" }, system.Requested.Select(r => r.Provider));
        Assert.All(system.Requested, r => Assert.Equal(LocationPlan.MovingEvery, r.MinTime));
        Assert.All(system.Requested, r => Assert.Equal(SharingEngine.ThresholdMeters, r.MinDistanceMeters));
        Assert.Contains("motion+", system.Calls);
        Assert.NotNull(system.Moved);

        // Quieto a los 5 min de arrancar, más el margen.
        var still = Assert.IsType<TimeSpan>(system.StillAlarm);
        Assert.InRange(still, LocationPlan.StillAfter, LocationPlan.StillAfter + SharingService.StillCheckMargin + TimeSpan.FromSeconds(1));
        Assert.True(system.HeartbeatAlarm >= SharingService.MinHeartbeatWait);
        Assert.NotNull(system.NetworkAvailable);
        Assert.False(Logged("restringida"));

        service.Stop();
        Assert.False(service.Running);
        Assert.False(service.Engine.Running);
        Assert.False(service.Listening);
        Assert.Equal(new[] { "still-", "heartbeat-", "retry-", "network-", "motion-", "remove" },
            system.Calls.SkipWhile(c => c != "still-"));
    }

    [Fact]
    public void Arrancar_DosVecesNoVuelveAPedir()
    {
        var (service, system) = Service();
        service.Start();
        var removes = system.Calls.Count(c => c == "remove");
        service.Start();
        Assert.Equal(removes, system.Calls.Count(c => c == "remove"));
        service.Stop();
        service.Stop();   // Ya parado: no quita nada más.
        Assert.Single(system.Calls, "network-");
    }

    [Fact]
    public void Arrancar_SinLocationManagerOSinProveedores()
    {
        var (service, system) = Service(s => s.ProviderList = null);
        service.Start();
        Assert.False(service.Listening);
        Assert.True(Logged("Sin LocationManager"));
        service.RequestFreshFix();   // Sin gestor: nada.
        Assert.Null(system.SingleFix);

        var (other, sys2) = Service(s => s.ProviderList = ["passive"]);
        other.Start();
        Assert.False(other.Listening);
        Assert.True(Logged("Ni GPS ni red"));
        Assert.Null(sys2.Moved);
        Assert.Null(sys2.StillAlarm);
    }

    [Fact]
    public void Arrancar_SinPermisoParaElServicioYLoDesactiva()
    {
        var (service, system) = Service(s => s.RequestThrows = new UnauthorizedAccessException("sin permiso"));
        service.Start();
        Assert.Equal(1, system.Stops);
        Assert.False(SharingState.Enabled);
        Assert.True(Logged("sin permiso de ubicación; se para"));

        var (other, sys2) = Service(s => s.ProvidersThrow = new InvalidOperationException("roto"));
        other.Start();
        Assert.Equal(0, sys2.Stops);
        Assert.True(Logged("No se pudo empezar a escuchar"));
    }

    [Fact]
    public void Arrancar_DejaEnElRegistroLosLimitesDeSegundoPlano()
    {
        var (service, _) = Service(s => s.Limits = new BackgroundLimits(false, true, true));
        service.Start();
        Assert.True(Logged("restringida en segundo plano"));
        Assert.True(Logged("ahorro de batería está activo"));
        Assert.True(Logged("no está excluida"));
        service.Stop();

        var (other, _) = Service(s => s.LimitsThrow = true);
        other.Start();
        Assert.True(Logged("No se pudieron leer los límites"));
        other.Stop();

        Assert.True(new BackgroundLimits(true, false, false).AllClear);
        Assert.False(new BackgroundLimits(true, true, false).AllClear);
    }

    [Fact]
    public void Arrancar_ConAlarmasYRedRotasSigue()
    {
        var (service, system) = Service(s =>
        {
            s.AlarmsThrow = true;
            s.NetworkThrows = true;
            s.CancelThrows = true;
            s.RemoveThrows = false;
        });
        service.Start();
        Assert.True(service.Listening);
        Assert.True(Logged("comprobación de móvil quieto"));
        Assert.True(Logged("latido de la posición"));
        Assert.True(Logged("No se pudo vigilar la red"));

        service.ScheduleRetry(TimeSpan.FromMinutes(2));
        Assert.True(Logged("reintento de lo pendiente"));

        system.RemoveThrows = true;
        service.Stop();   // Cancelar y quitar fallan en silencio.
        Assert.False(service.Listening);
    }

    [Fact]
    public void SinVigilanciaDeRedNoLaQuitaAlParar()
    {
        var (service, system) = Service(s => s.CanWatchNetwork = false);
        service.Start();
        service.Stop();
        Assert.DoesNotContain("network-", system.Calls);
    }

    [Fact]
    public void SinSensorDeMovimientoNoHayAlarmaDeQuieto()
    {
        var (service, system) = Service(s => s.MotionAvailable = false);
        service.Start();
        Assert.Null(system.StillAlarm);
        Assert.False(service.MotionAvailable);
    }

    // -----------------------------------------------------------------------
    // Modos de LocationPlan
    // -----------------------------------------------------------------------

    [Fact]
    public void Quieto_SinGpsSoloRedYPasivaYSinAlarma()
    {
        var (service, system) = Service();
        service.Start();

        service.ApplyTracking(TrackingMode.Still);
        Assert.Equal(new[] { "network", "passive" }, system.Requested.Select(r => r.Provider));
        Assert.Equal(LocationPlan.StillNetworkEvery, system.Requested[0].MinTime);
        Assert.Equal(LocationPlan.StillPassiveEvery, system.Requested[1].MinTime);
        Assert.Null(system.StillAlarm);

        service.ApplyTracking(TrackingMode.Moving);
        Assert.Equal(new[] { "gps", "network" }, system.Requested.Select(r => r.Provider));
        Assert.NotNull(system.StillAlarm);
    }

    [Fact]
    public void ApplyTracking_ParadoNoHaceNadaYSinPermisoPara()
    {
        var (service, system) = Service();
        service.ApplyTracking(TrackingMode.Still);
        Assert.Empty(system.Requested);

        service.Start();
        system.RequestThrows = new UnauthorizedAccessException("retirado");
        service.ApplyTracking(TrackingMode.Still);
        Assert.Equal(1, system.Stops);
        Assert.False(SharingState.Enabled);

        system.RequestThrows = new InvalidOperationException("otro");
        Assert.Throws<InvalidOperationException>(() => service.ApplyTracking(TrackingMode.Moving));
    }

    [Fact]
    public void AlarmaDeQuieto_PasaAQuietoOSeReprograma()
    {
        var (service, system) = Service();
        service.OnStillAlarm();   // Parado: nada.
        Assert.Null(system.StillAlarm);

        service.Start();
        // Recién arrancado sigue «moviéndose»: se vuelve a programar.
        system.SetStillAlarm(TimeSpan.Zero);
        service.OnStillAlarm();
        Assert.True(system.StillAlarm > TimeSpan.Zero);

        // Arrancó hace más de 5 min y nada se ha movido: quieto, el motor pide quitar el GPS.
        service.Engine.BeginTracking(DateTimeOffset.UtcNow - LocationPlan.StillAfter - TimeSpan.FromMinutes(1));
        service.OnStillAlarm();
        Assert.Equal(TrackingMode.Still, service.Engine.Mode);
        Assert.Equal(new[] { "network", "passive" }, system.Requested.Select(r => r.Provider));
        Assert.Null(system.StillAlarm);

        // Con la espera ya pasada, la alarma va al mínimo.
        system.LastMotion = null;
        service.ApplyTracking(TrackingMode.Moving);
        Assert.Equal(SharingService.StillCheckMargin, system.StillAlarm);
    }

    [Fact]
    public async Task Movimiento_EnciendeElGpsYPromueveLoDeAntes()
    {
        var (service, system) = Service();
        service.Start();
        service.Engine.BeginTracking(DateTimeOffset.UtcNow - TimeSpan.FromHours(1));
        service.OnStillAlarm();
        Assert.Equal(TrackingMode.Still, service.Engine.Mode);

        var now = DateTimeOffset.UtcNow;
        system.LastMotion = now;
        system.Moved!(now);
        Assert.Equal(TrackingMode.Moving, service.Engine.Mode);
        Assert.Contains(system.Requested, r => r.Provider == "gps");
        await Until(() => system.Lock!.Releases > 0 && !system.Lock.IsHeld);
    }

    [Fact]
    public void ProveedoresEncendidosYApagadosVanAlRegistro()
    {
        var (service, _) = Service();
        service.ProviderChanged("gps", false);
        service.ProviderChanged("gps", true);
        Assert.True(Logged("Proveedor de ubicación apagado: gps"));
        Assert.True(Logged("Proveedor de ubicación encendido: gps"));
    }

    // -----------------------------------------------------------------------
    // Latido y lectura suelta
    // -----------------------------------------------------------------------

    [Fact]
    public void Latido_ParadoNoHaceNadaYEnMarchaSeReprograma()
    {
        var (service, system) = Service();
        service.OnHeartbeatAlarm();
        Assert.Null(system.HeartbeatAlarm);

        service.Start();
        system.SetHeartbeatAlarm(TimeSpan.Zero);
        service.OnHeartbeatAlarm();
        Assert.True(system.HeartbeatAlarm >= SharingService.MinHeartbeatWait);
    }

    [Fact]
    public async Task LecturaSuelta_UnaRecienteDelSistemaValeSinEncenderNada()
    {
        var (service, system) = Service();
        service.RequestFreshFix();   // Parado: nada.
        Assert.Equal(0, system.Lock!.Acquires);

        service.Start();
        var now = DateTimeOffset.UtcNow;
        system.Known["gps"] = Reading("gps", now - TimeSpan.FromMinutes(1));
        system.Known["network"] = Reading("network", now - TimeSpan.FromSeconds(10));
        system.Known["passive"] = Reading("passive", now - TimeSpan.FromHours(1));   // Vieja: no vale.

        service.RequestFreshFix();
        Assert.Null(system.SingleFix);
        await Until(() => SharingEngine.LastFix is not null || system.Lock.Releases >= 2);
        await Until(() => !system.Lock.IsHeld);

        // La más nueva gana aunque venga después en la lista.
        system.Known.Clear();
        system.Known["gps"] = Reading("gps", now - TimeSpan.FromSeconds(5));
        system.Known["network"] = Reading("network", now - TimeSpan.FromSeconds(50));
        service.RequestFreshFix();
        Assert.Null(system.SingleFix);
        await Until(() => !system.Lock.IsHeld);
    }

    [Fact]
    public async Task LecturaSuelta_PideALaRedYSoloVaLaPrimeraRespuesta()
    {
        var (service, system) = Service();
        service.Start();

        service.RequestFreshFix();
        var (provider, timeout, done) = Assert.IsType<(string, TimeSpan, Action<LocationReading?>)>(system.SingleFix);
        Assert.Equal("network", provider);
        Assert.Equal(LocationPlan.FreshFixTimeout, timeout);
        Assert.True(system.Lock!.IsHeld);

        done(Reading("network", DateTimeOffset.UtcNow));
        done(null);   // El tiempo máximo después de la lectura: no cuenta.
        await Until(() => !system.Lock.IsHeld);
        Assert.False(Logged("ninguna lectura a tiempo"));
    }

    [Fact]
    public void LecturaSuelta_SinRespuestaATiempoLoApunta()
    {
        var (service, system) = Service(s => s.EnabledThrows = true);
        service.Start();
        service.RequestFreshFix();
        var fix = Assert.IsType<(string, TimeSpan, Action<LocationReading?>)>(system.SingleFix);
        Assert.Equal("gps", fix.Item1);   // La red falla al preguntar: cuenta como apagada.

        fix.Item3(null);
        Assert.True(Logged("ninguna lectura a tiempo"));
        Assert.False(system.Lock!.IsHeld);
    }

    [Fact]
    public void LecturaSuelta_SinProveedoresEncendidosOConErrores()
    {
        var (service, system) = Service(s => s.Enabled.Clear());
        service.Start();
        service.RequestFreshFix();
        Assert.Null(system.SingleFix);
        Assert.True(Logged("ni la red ni el GPS están encendidos"));
        Assert.False(system.Lock!.IsHeld);

        system.LastKnownThrows = new UnauthorizedAccessException("sin permiso");
        service.RequestFreshFix();
        Assert.True(Logged("Latido: sin permiso de ubicación"));

        system.LastKnownThrows = new InvalidOperationException("roto");
        service.RequestFreshFix();
        Assert.True(Logged("Latido: no se pudo pedir una lectura"));
        Assert.False(system.Lock.IsHeld);
    }

    // -----------------------------------------------------------------------
    // Reintento, red y ciclo
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Reintento_SoloEnMarchaYUnaVueltaDelCiclo()
    {
        var (service, system) = Service();
        service.ScheduleRetry(TimeSpan.FromMinutes(2));
        Assert.Null(system.RetryAlarm);
        service.OnRetryAlarm();
        Assert.False(Logged("Reintento de lo que quedó"));

        service.Start();
        service.ScheduleRetry(TimeSpan.FromMinutes(2));
        Assert.Equal(TimeSpan.FromMinutes(2), system.RetryAlarm);

        service.OnRetryAlarm();
        Assert.True(Logged("Reintento de lo que quedó sin enviar"));
        await Until(() => system.Lock!.Releases > 0 && !system.Lock.IsHeld);
    }

    [Fact]
    public void Reintento_UnoYaProgramadoAntesNoSeAplaza()
    {
        var (service, system) = Service();
        service.Start();

        // Sin red: 15 min. Cada lectura o vuelta del ciclo lo vuelve a pedir y no debe aplazarse.
        service.ScheduleRetry(TimeSpan.FromMinutes(15));
        Assert.Equal(TimeSpan.FromMinutes(15), system.RetryAlarm);
        service.ScheduleRetry(TimeSpan.FromMinutes(15));
        service.ScheduleRetry(TimeSpan.FromMinutes(20));
        Assert.Equal(TimeSpan.FromMinutes(15), system.RetryAlarm);

        // Con red (2 min) sí se adelanta.
        service.ScheduleRetry(TimeSpan.FromMinutes(2));
        Assert.Equal(TimeSpan.FromMinutes(2), system.RetryAlarm);

        // Tras saltar, el siguiente se programa de nuevo aunque sea más tarde.
        service.OnRetryAlarm();
        service.ScheduleRetry(TimeSpan.FromMinutes(15));
        Assert.Equal(TimeSpan.FromMinutes(15), system.RetryAlarm);

        // Y al parar y volver a arrancar, también.
        service.Stop();
        service.Start();
        service.ScheduleRetry(TimeSpan.FromMinutes(20));
        Assert.Equal(TimeSpan.FromMinutes(20), system.RetryAlarm);
        service.Stop();
    }

    [Fact]
    public async Task VueltaDeLaRed_EnviaLoPendienteSoloSiLoHay()
    {
        var world = new World(_host.Phone);
        await world.GroupAsync("Casa");
        await SharingState.GetSharingGroupsAsync(_host.Phone.Service, true, TimeSpan.Zero);
        var (service, system) = Service();
        service.Start();

        // Nada pendiente: la red va y viene sin hacer nada.
        system.NetworkAvailable!();
        await Until(() => system.Lock!.Releases > 0 && !system.Lock.IsHeld);
        Assert.False(Logged("Ha vuelto la red"));

        // Sin red, la posición se queda en la cola; al volver, sale.
        system.Internet = false;
        await service.Engine.ProcessReadingAsync(new LocationReading("gps", 40, -3, 8, null, DateTimeOffset.UtcNow));
        Assert.Equal(1, await _host.Outbox.PendingCountAsync());
        system.Internet = true;
        system.NetworkAvailable!();
        await Until(() => Logged("Ha vuelto la red"));
        await Until(() => !system.Lock!.IsHeld);

        service.Stop();
        system.NetworkAvailable!();   // Parado: no hace nada.
    }

    [Fact]
    public async Task VueltaDeLaRed_ConLaColaRotaLoApunta()
    {
        var (service, system) = Service();
        service.Start();
        system.GetThrows = true;
        system.NetworkAvailable!();
        await Until(() => Logged("No se pudo enviar lo pendiente al volver la red"));
        await Until(() => !system.Lock!.IsHeld);
    }

    [Fact]
    public async Task Ciclo_ArrancaConElTemporizador()
    {
        var system = new FakeSystem(_host.Services);
        var service = new SharingService(system) { FirstCycleAfter = TimeSpan.Zero };
        service.Start();
        await Until(() => system.Lock!.Releases > 0);
        service.Stop();
    }

    // -----------------------------------------------------------------------
    // Bloqueo de CPU y lo que pide el motor
    // -----------------------------------------------------------------------

    [Fact]
    public void BloqueoDeCpu_LlevaLaCuenta()
    {
        var (service, system) = Service();
        var cpu = system.Lock!;
        service.AcquireWakeLock();
        service.AcquireWakeLock();
        service.ReleaseWakeLock();
        Assert.True(cpu.IsHeld);
        service.ReleaseWakeLock();
        Assert.False(cpu.IsHeld);
        service.ReleaseWakeLock();   // De más: no pasa nada.
        Assert.Equal(1, cpu.Releases);

        // Caducado por tiempo con trabajos contados: la cuenta empieza de nuevo.
        service.AcquireWakeLock();
        service.AcquireWakeLock();
        cpu.IsHeld = false;
        service.AcquireWakeLock();
        service.ReleaseWakeLock();
        Assert.False(cpu.IsHeld);

        cpu.Throws = true;
        service.AcquireWakeLock();
        Assert.True(Logged("No se pudo coger el bloqueo de CPU"));
    }

    [Fact]
    public void Parar_ConLaRedYElBloqueoRotosNoLanza()
    {
        var (service, system) = Service(s => s.StopNetworkThrows = true);
        service.Start();
        service.AcquireWakeLock();
        system.Lock!.ReleaseThrows = true;
        service.Stop();
        Assert.Contains("network-", system.Calls);
        Assert.Equal(1, system.Lock.Releases);
    }

    [Fact]
    public void SinGestorDeUbicacionLasPeticionesNoHacenNada()
    {
        var (service, system) = Service(s => s.ProviderList = null);
        service.Start();
        service.ApplyTracking(TrackingMode.Still);
        Assert.Empty(system.Requested);
        Assert.DoesNotContain("remove", system.Calls);
    }

    [Fact]
    public void BloqueoDeCpu_SinGestorDeEnergiaNoLanza()
    {
        var (service, _) = Service(s => s.Lock = null);
        service.AcquireWakeLock();
        service.ReleaseWakeLock();
    }

    [Fact]
    public void LoQuePideElMotor_PasaAlSistema()
    {
        var (service, system) = Service();
        system.LastMotion = DateTimeOffset.UnixEpoch;
        Assert.True(service.MotionAvailable);
        Assert.Equal(DateTimeOffset.UnixEpoch, service.LastMotion);
        Assert.True(service.PushConfigured);
        Assert.NotNull(service.Get<FamilyService>());
        Assert.Same(system.Fallback, service.FallbackNotifier());
        Assert.InRange(service.DistanceMeters(40, -3, 40.001, -3), 100, 120);

        Assert.Equal(50, service.ReadBattery());
        system.Battery = 120;
        Assert.Equal(-1, service.ReadBattery());
        system.Battery = null;
        Assert.Equal(-1, service.ReadBattery());
        system.BatteryThrows = true;
        Assert.Equal(-1, service.ReadBattery());

        Assert.True(service.IsOnline());
        system.Internet = false;
        Assert.False(service.IsOnline());
        system.Internet = null;
        Assert.True(service.IsOnline());
        system.InternetThrows = true;
        Assert.True(service.IsOnline());
    }

    // -----------------------------------------------------------------------
    // Avisos: canal y botones (NotificationPlan)
    // -----------------------------------------------------------------------

    private static NotificationContent Content(string channel, string type) =>
        new(channel, type, Guid.NewGuid(), Guid.NewGuid(), "Casa", "Ana", "Cole", "enter", 40.5, -3.25);

    [Fact]
    public void Aviso_SosConAlarmaVaPorElCanalSinSonidoYConSilenciar()
    {
        var started = 0;
        var c = Content("sos", EventTypes.Sos);
        var spec = NotificationPlan.ForEvent(c, sosLoud: true, () => { started++; return true; });

        Assert.Equal(1, started);
        Assert.Equal(NotificationRules.ChannelSosAlarm, spec.Channel);
        Assert.True(spec.IsSos);
        Assert.True(spec.Loud);
        Assert.True(spec.SilenceAction);
        Assert.False(spec.OwnSoundAndVibration);
        Assert.True(spec.MaxPriority);
        Assert.Equal(NotificationKind.Alarm, spec.Kind);
        Assert.Equal(NotificationRules.NotificationIdFor(c.EventId), spec.Id);
        Assert.Equal(NotificationRules.EventLink(c), spec.Link);
        Assert.Equal(NotificationTexts.Build(c), (spec.Title, spec.Body));
        Assert.False(string.IsNullOrWhiteSpace(NotificationSpec.SilenceText));
    }

    [Fact]
    public void Aviso_SosSinAlarmaOSiNoArrancaSuenaElPropioAviso()
    {
        var started = 0;
        var quiet = NotificationPlan.ForEvent(Content("sos", EventTypes.Sos), sosLoud: false, () => { started++; return true; });
        Assert.Equal(0, started);   // Sin el ajuste, la alarma ni se intenta.
        Assert.Equal(NotificationRules.ChannelSos, quiet.Channel);
        Assert.True(quiet.OwnSoundAndVibration);
        Assert.False(quiet.SilenceAction);

        var failed = NotificationPlan.ForEvent(Content("sos", EventTypes.Sos), sosLoud: true, () => false);
        Assert.Equal(NotificationRules.ChannelSos, failed.Channel);
        Assert.False(failed.Loud);
        Assert.True(failed.OwnSoundAndVibration);
    }

    [Fact]
    public void Aviso_ZonasYSolicitudesNormalesSinAlarma()
    {
        var started = 0;
        var zone = NotificationPlan.ForEvent(Content("zones", EventTypes.ZoneEvent), true, () => { started++; return true; });
        Assert.Equal(NotificationRules.ChannelZones, zone.Channel);
        Assert.Equal(NotificationKind.Status, zone.Kind);
        Assert.False(zone.MaxPriority);
        Assert.False(zone.SilenceAction);
        Assert.False(zone.OwnSoundAndVibration);

        var request = NotificationPlan.ForEvent(Content("requests", EventTypes.JoinRequest), true, () => { started++; return true; });
        Assert.Equal(NotificationRules.ChannelRequests, request.Channel);
        Assert.Equal(NotificationKind.Social, request.Kind);
        Assert.False(request.MaxPriority);
        Assert.Equal(0, started);
    }

    [Fact]
    public void Canales_LosCincoConSuSonidoYVibracion()
    {
        var channels = NotificationPlan.Channels.ToDictionary(c => c.Id);
        Assert.Equal(new[] { "sos", "sos_alarm", "zones", "requests", "service" }, NotificationPlan.Channels.Select(c => c.Id));

        var sos = channels["sos"];
        Assert.Equal(ChannelImportance.High, sos.Importance);
        Assert.Equal(ChannelSound.Alarm, sos.Sound);
        Assert.Same(NotificationPlan.SosVibration, sos.VibrationPattern);
        Assert.True(sos.BypassDnd && sos.PublicOnLockscreen && sos.Lights);
        Assert.Equal("SOS", sos.Name);

        var alarm = channels["sos_alarm"];
        Assert.Equal(ChannelSound.None, alarm.Sound);
        Assert.False(alarm.Vibration);
        Assert.Null(alarm.VibrationPattern);
        Assert.True(alarm.BypassDnd);

        Assert.Equal(ChannelImportance.Default, channels["zones"].Importance);
        Assert.Equal(ChannelSound.System, channels["requests"].Sound);
        Assert.Null(channels["requests"].Vibration);

        var service = channels["service"];
        Assert.Equal(ChannelImportance.Low, service.Importance);
        Assert.False(service.ShowBadge);
        Assert.Equal(ChannelSound.None, service.Sound);
        Assert.All(NotificationPlan.Channels, c => Assert.False(string.IsNullOrWhiteSpace(c.Name)));
    }
}
