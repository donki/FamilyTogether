using FamilyTogether.Mobile.Services;
using FamilyTogether.Mobile.Services.Native;

namespace FamilyTogether.Core.Tests.Ui;

/// <summary>Android para <see cref="SharingControl"/>, a mano.</summary>
internal sealed class FakeControlSystem : ISharingControlSystem
{
    public bool Fine { get; set; } = true;
    public bool Background { get; set; } = true;
    public bool GrantFine { get; set; } = true;
    public bool GrantBackground { get; set; } = true;
    public bool HasSeparateBackgroundPermission { get; set; } = true;
    public bool RequestThrows { get; set; }
    public int FineRequests { get; private set; }
    public int BackgroundRequests { get; private set; }
    public bool ServiceRunning { get; set; }
    public int Starts { get; private set; }
    public int Stops { get; private set; }
    public bool StartThrows { get; set; }
    public Func<TimeSpan, Task<LocationReading?>> Fix { get; set; } = _ => Task.FromResult<LocationReading?>(null);
    public List<LocationReading?> Providers { get; } = [];
    public bool ProvidersThrow { get; set; }
    public BackgroundLimits Limits { get; set; } = new(true, false, false);
    public bool LimitsThrow { get; set; }
    public bool HasBatteryOptimizations { get; set; } = true;
    public HashSet<string> Opens { get; } = [];
    public List<string> Opened { get; } = [];
    public (string?, string?, string?) Device { get; set; } = ("Xiaomi", "Redmi", "arm64-v8a");

    public bool HasFinePermission() => Fine;
    public bool HasBackgroundPermission() => Fine && Background;

    public Task RequestFinePermissionAsync()
    {
        if (RequestThrows)
            throw new InvalidOperationException("permiso");
        FineRequests++;
        Fine = GrantFine;
        return Task.CompletedTask;
    }

    public Task RequestBackgroundPermissionAsync()
    {
        BackgroundRequests++;
        Background = GrantBackground;
        return Task.CompletedTask;
    }

    public void StartService()
    {
        if (StartThrows)
            throw new InvalidOperationException("servicio");
        Starts++;
    }

    public void StopService() => Stops++;
    public Task<LocationReading?> CurrentFixAsync(TimeSpan timeout) => Fix(timeout);
    public IReadOnlyList<LocationReading?> LastKnownFromProviders() =>
        ProvidersThrow ? throw new InvalidOperationException("proveedores") : Providers;
    public BackgroundLimits ReadBackgroundLimits() => LimitsThrow ? throw new InvalidOperationException("limites") : Limits;

    private bool Open(string what)
    {
        Opened.Add(what);
        return Opens.Contains(what);
    }

    public bool TryOpenIgnoreBatteryRequest() => Open("ignore");
    public bool TryOpenBatteryOptimizationList() => Open("list");
    public bool TryOpenAppDetails() => Open("details");
    public bool TryOpenSettings() => Open("settings");
    public bool TryOpenComponent(string package, string activity) => Open(package);
}

internal sealed class FakeTrigger : IMotionTrigger
{
    public string? Description { get; set; } = "Sensor, 0.1 mA";
    public bool Accepts { get; set; } = true;
    public bool FindThrows { get; set; }
    public bool RequestThrows { get; set; }
    public bool CancelThrows { get; set; }
    public int Requests { get; private set; }
    public int Cancels { get; private set; }

    public string? Find() => FindThrows ? throw new InvalidOperationException("sensor") : Description;

    public bool Request()
    {
        Requests++;
        return RequestThrows ? throw new InvalidOperationException("armar") : Accepts;
    }

    public void Cancel()
    {
        Cancels++;
        if (CancelThrows)
            throw new InvalidOperationException("cancelar");
    }
}

/// <summary>
/// Lo que hacía <c>Platforms\Android\LocationSharing</c> (<see cref="SharingControl"/>) y
/// <c>SignificantMotion</c> (<see cref="MotionWatch"/>), sacado a Services\Native.
/// </summary>
public class SharingControlTests : IDisposable
{
    private readonly MemoryStore _store = new();
    private readonly List<string> _log = [];

    public SharingControlTests()
    {
        SharingState.Store = () => _store;
        SharingState.Reset();
        SharingEngine.LastFix = null;
        NativeLog.Logcat = (level, line) => { lock (_log) _log.Add($"{level} {line}"); };
    }

    public void Dispose()
    {
        SharingState.Store = () => null;
        SharingState.Reset();
        SharingEngine.LastFix = null;
        NativeLog.Logcat = null;
    }

    private bool Logged(string text)
    {
        lock (_log) return _log.Any(l => l.Contains(text, StringComparison.Ordinal));
    }

    // -----------------------------------------------------------------------
    // Permisos
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Permisos_EnDosPasos()
    {
        var system = new FakeControlSystem { Fine = false, Background = false };
        var control = new SharingControl(system);

        Assert.Equal(LocationPermissionState.Denied, await control.CheckPermissionAsync());
        Assert.Equal(LocationPermissionState.Always, await control.RequestPermissionAsync());
        Assert.Equal(1, system.FineRequests);
        Assert.Equal(1, system.BackgroundRequests);

        // Ya está todo: no se pide nada más.
        Assert.Equal(LocationPermissionState.Always, await control.RequestPermissionAsync());
        Assert.Equal(1, system.FineRequests);
        Assert.Equal(1, system.BackgroundRequests);
    }

    [Fact]
    public async Task Permisos_SinPrecisaNoSigueYSinSegundoPlanoQuedaMientrasSeUsa()
    {
        var system = new FakeControlSystem { Fine = false, Background = false, GrantFine = false };
        var control = new SharingControl(system);
        Assert.Equal(LocationPermissionState.Denied, await control.RequestPermissionAsync());
        Assert.Equal(0, system.BackgroundRequests);

        system.GrantFine = true;
        system.GrantBackground = false;
        Assert.Equal(LocationPermissionState.WhileInUse, await control.RequestPermissionAsync());

        // Antes de Android 10 no hay segundo paso.
        system.HasSeparateBackgroundPermission = false;
        await control.RequestPermissionAsync();
        Assert.Equal(1, system.BackgroundRequests);
    }

    [Fact]
    public async Task Permisos_SiFallaLaPeticionDevuelveLoQueHay()
    {
        var system = new FakeControlSystem { Fine = false, RequestThrows = true };
        Assert.Equal(LocationPermissionState.Denied, await new SharingControl(system).RequestPermissionAsync());
        Assert.True(Logged("No se pudo pedir el permiso de ubicación"));
    }

    // -----------------------------------------------------------------------
    // Servicio
    // -----------------------------------------------------------------------

    [Fact]
    public void Servicio_ArrancarSoloConPermisoYPararSiempre()
    {
        var system = new FakeControlSystem { Fine = false };
        var control = new SharingControl(system);

        control.Start();
        Assert.True(SharingState.Enabled);
        Assert.Equal(0, system.Starts);
        Assert.True(Logged("Start sin permiso"));

        system.Fine = true;
        control.Start();
        Assert.Equal(1, system.Starts);

        system.ServiceRunning = true;
        Assert.True(control.IsRunning);
        control.Stop();
        Assert.False(SharingState.Enabled);
        Assert.Equal(1, system.Stops);
    }

    [Fact]
    public void Servicio_AlAbrirLaAppSeReanudaSiHaceFalta()
    {
        var system = new FakeControlSystem();
        var control = new SharingControl(system);

        control.ResumeIfEnabled();   // No compartía.
        Assert.Equal(0, system.Starts);

        SharingState.Enabled = true;
        system.ServiceRunning = true;
        control.ResumeIfEnabled();   // Ya vivo.
        Assert.Equal(0, system.Starts);

        system.ServiceRunning = false;
        system.Fine = false;
        control.ResumeIfEnabled();   // Sin permiso.
        Assert.Equal(0, system.Starts);

        system.Fine = true;
        control.ResumeIfEnabled();
        Assert.Equal(1, system.Starts);

        system.StartThrows = true;
        control.ResumeIfEnabled();
        Assert.True(Logged("No se pudo reanudar"));
    }

    // -----------------------------------------------------------------------
    // Posición del SOS
    // -----------------------------------------------------------------------

    [Fact]
    public async Task Sos_LecturaFrescaOVieja()
    {
        var now = DateTimeOffset.UtcNow;
        var system = new FakeControlSystem
        {
            Fix = t =>
            {
                Assert.Equal(SharingControl.FreshFixTimeout, t);
                return Task.FromResult<LocationReading?>(new LocationReading(null, 40, -3, 12, null, now));
            },
        };
        var control = new SharingControl(system);

        var fresh = await control.GetCurrentOrLastAsync();
        Assert.Equal((40d, -3d, 12d, now, false), fresh);

        system.Fix = _ => Task.FromResult<LocationReading?>(new LocationReading(null, 41, -4, null, null, now.AddMinutes(-5)));
        var old = await control.GetCurrentOrLastAsync();
        Assert.Equal(0d, old!.Value.Accuracy);
        Assert.True(old.Value.Stale);
    }

    [Fact]
    public async Task Sos_SinLecturaUsaLaUltimaConocida()
    {
        var now = DateTimeOffset.UtcNow;
        var system = new FakeControlSystem();
        system.Providers.Add(new LocationReading("network", 40.1, -3.1, 30, null, now.AddSeconds(-30)));
        system.Providers.Add(null);
        var control = new SharingControl(system);

        var last = await control.GetCurrentOrLastAsync();
        Assert.Equal(40.1, last!.Value.Lat);

        // La lectura falla: también la última conocida.
        system.Fix = _ => throw new TimeoutException("sin GPS");
        Assert.Equal(40.1, (await control.GetCurrentOrLastAsync())!.Value.Lat);
        Assert.True(Logged("SOS sin lectura fresca: TimeoutException"));
    }

    [Fact]
    public async Task Sos_SinPermisoOProveedoresRotosSoloLaDelServicio()
    {
        var system = new FakeControlSystem { Fine = false };
        system.Providers.Add(new LocationReading("network", 40.1, -3.1, 30, null, DateTimeOffset.UtcNow));
        var control = new SharingControl(system);
        Assert.Null(await control.GetCurrentOrLastAsync());

        system.Fine = true;
        system.ProvidersThrow = true;
        Assert.Null(await control.GetCurrentOrLastAsync());
        Assert.True(Logged("No se pudo leer la última ubicación conocida"));
    }

    // -----------------------------------------------------------------------
    // Batería y ajustes
    // -----------------------------------------------------------------------

    [Fact]
    public void Bateria_SoloBienSiExcluidaYSinRestringir()
    {
        var system = new FakeControlSystem();
        var control = new SharingControl(system);
        Assert.True(control.IsIgnoringBatteryOptimizations);

        system.Limits = new BackgroundLimits(true, true, false);
        Assert.False(control.IsIgnoringBatteryOptimizations);
        system.Limits = new BackgroundLimits(false, false, false);
        Assert.False(control.IsIgnoringBatteryOptimizations);
        system.LimitsThrow = true;
        Assert.False(control.IsIgnoringBatteryOptimizations);
    }

    [Fact]
    public void Bateria_AbreElDialogoLaListaOLaFicha()
    {
        var system = new FakeControlSystem { Limits = new BackgroundLimits(false, false, false) };
        var control = new SharingControl(system);

        system.Opens.Add("ignore");
        control.OpenBatteryOptimizationSettings();
        Assert.Equal(new[] { "ignore" }, system.Opened);

        system.Opened.Clear();
        system.Opens.Clear();
        system.Opens.Add("list");
        control.OpenBatteryOptimizationSettings();
        Assert.Equal(new[] { "ignore", "list" }, system.Opened);

        system.Opened.Clear();
        system.Opens.Clear();
        control.OpenBatteryOptimizationSettings();   // Nada abre: la ficha y, si no, Ajustes.
        Assert.Equal(new[] { "ignore", "list", "details", "settings" }, system.Opened);

        // Excluida pero «Restringida»: directamente la ficha de la app.
        system.Opened.Clear();
        system.Opens.Add("details");
        system.Limits = new BackgroundLimits(true, true, false);
        control.OpenBatteryOptimizationSettings();
        Assert.Equal(new[] { "details" }, system.Opened);

        // Android 5: no existe.
        system.Opened.Clear();
        system.HasBatteryOptimizations = false;
        control.OpenBatteryOptimizationSettings();
        Assert.Empty(system.Opened);
    }

    [Fact]
    public void Fabricante_PistaYPantallaDeAutoinicio()
    {
        var system = new FakeControlSystem();
        var control = new SharingControl(system);
        Assert.Equal(Autostart.Hint(Vendor.Xiaomi), control.ManufacturerAutostartHint);

        var first = Autostart.Screens(Vendor.Xiaomi)[0].Package;
        system.Opens.Add(first);
        control.OpenManufacturerAutostartSettings();
        Assert.Equal(first, system.Opened[0]);

        // Emulador (x86): genérico, a la ficha de la app.
        system.Device = ("Xiaomi", "Redmi", "x86_64");
        system.Opened.Clear();
        Assert.Equal(Autostart.Hint(Vendor.Other), control.ManufacturerAutostartHint);
        control.OpenManufacturerAutostartSettings();
        Assert.Contains("details", system.Opened);
    }

    // -----------------------------------------------------------------------
    // Sensor de movimiento significativo
    // -----------------------------------------------------------------------

    [Fact]
    public void Movimiento_SeArmaYSeRearmaTrasCadaDisparo()
    {
        var trigger = new FakeTrigger();
        var watch = new MotionWatch(trigger);
        var moved = new List<DateTimeOffset>();
        watch.Moved += moved.Add;

        watch.Start();
        Assert.True(watch.Available);
        Assert.True(Logged("Sensor de movimiento significativo: activo (Sensor, 0.1 mA)"));

        var now = DateTimeOffset.UtcNow;
        watch.Triggered(now);
        watch.Triggered(now.AddMinutes(1));   // Dentro de los 10 min: no se repite en el registro.
        Assert.Equal(now.AddMinutes(1), watch.LastMotion);
        Assert.Equal(2, moved.Count);
        Assert.Equal(3, trigger.Requests);
        lock (_log) Assert.Single(_log, l => l.Contains("se está moviendo", StringComparison.Ordinal));

        // No se deja volver a armar: deja de estar disponible.
        trigger.Accepts = false;
        watch.Triggered(now.AddMinutes(20));
        Assert.False(watch.Available);

        watch.Stop();
        Assert.Equal(1, trigger.Cancels);
    }

    [Fact]
    public void Movimiento_SinSensorOConFallosNoLanza()
    {
        var none = new FakeTrigger { Description = null };
        var watch = new MotionWatch(none);
        watch.Start();
        Assert.False(watch.Available);
        Assert.True(Logged("Sin sensor de movimiento significativo"));
        watch.Triggered(DateTimeOffset.UtcNow);   // Sin sensor no se arma nada.
        Assert.Equal(0, none.Requests);
        watch.Stop();
        Assert.Equal(0, none.Cancels);

        var broken = new MotionWatch(new FakeTrigger { FindThrows = true });
        broken.Start();
        Assert.True(Logged("No se pudo usar el sensor"));

        var refuses = new FakeTrigger { Accepts = false };
        var off = new MotionWatch(refuses);
        off.Start();
        Assert.False(off.Available);
        Assert.True(Logged("no se pudo armar"));

        var throwing = new FakeTrigger { RequestThrows = true, CancelThrows = true };
        var bad = new MotionWatch(throwing);
        bad.Moved += _ => throw new InvalidOperationException("oyente");
        bad.Start();
        Assert.True(Logged("No se pudo armar el sensor"));
        bad.Triggered(DateTimeOffset.UtcNow);
        Assert.True(Logged("Error al avisar del movimiento"));
        bad.Stop();
        Assert.False(bad.Available);
    }
}
