using FamilyTogether.Mobile.Services.Native;

namespace FamilyTogether.Core.Tests.Ui;

/// <summary>
/// Lo que hacían <c>BootReceiver</c>, <c>MainActivity</c>, <c>BackgroundLimits.Read</c> y
/// <c>Notifier</c> de Platforms\Android, sacado a Services\Native.
/// </summary>
public class NativeExtrasTests : IDisposable
{
    private readonly MemoryStore _store = new();
    private readonly List<string> _log = [];

    public NativeExtrasTests()
    {
        SharingState.Store = () => _store;
        SharingState.Reset();
        NativeLog.Logcat = (level, line) => { lock (_log) _log.Add($"{level} {line}"); };
    }

    public void Dispose()
    {
        SharingState.Store = () => null;
        SharingState.Reset();
        NativeLog.Logcat = null;
    }

    private bool Logged(string text)
    {
        lock (_log) return _log.Any(l => l.Contains(text, StringComparison.Ordinal));
    }

    // -----------------------------------------------------------------------
    // Arranque del móvil, enlaces y límites de segundo plano
    // -----------------------------------------------------------------------

    [Fact]
    public void Arranque_SoloSiSeCompartiaYConPermisoDeSegundoPlano()
    {
        var starts = 0;
        SharingControl.ResumeAfterBoot("boot", () => true, () => starts++);
        Assert.Equal(0, starts);

        SharingState.Enabled = true;
        SharingControl.ResumeAfterBoot("boot", () => false, () => starts++);
        Assert.Equal(0, starts);
        Assert.True(Logged("falta el permiso de segundo plano"));

        SharingControl.ResumeAfterBoot("android.intent.action.BOOT_COMPLETED", () => true, () => starts++);
        Assert.Equal(1, starts);
        Assert.True(Logged("Arranque (android.intent.action.BOOT_COMPLETED)"));

        SharingControl.ResumeAfterBoot("boot", () => throw new InvalidOperationException("permiso"), () => starts++);
        Assert.True(Logged("Error al reanudar la compartición tras el arranque"));
    }

    [Fact]
    public void Enlaces_SoloLosDeLaAppYSinRomperNada()
    {
        var handled = new List<string>();
        NotificationRules.DeliverLink(() => "familytogether://join?code=ABC", handled.Add);
        NotificationRules.DeliverLink(() => "https://example.org", handled.Add);
        NotificationRules.DeliverLink(() => null, handled.Add);
        Assert.Equal(new[] { "familytogether://join?code=ABC" }, handled);

        NotificationRules.DeliverLink(() => "familytogether://event", _ => throw new FormatException("mal"));
        Assert.True(Logged("No se pudo entregar el enlace"));
    }

    [Fact]
    public void Limites_SegunLoQueExisteYLoQueFalla()
    {
        // Android 5: ni optimización ni restricciones.
        Assert.Equal(new BackgroundLimits(true, false, false), BackgroundLimits.From(null, null, null));
        Assert.Equal(new BackgroundLimits(false, true, true), BackgroundLimits.From(() => false, () => true, () => true));

        var broken = BackgroundLimits.From(() => throw new InvalidOperationException("a"),
            () => throw new InvalidOperationException("b"), () => throw new InvalidOperationException("c"));
        Assert.Equal(new BackgroundLimits(false, false, false), broken);
        Assert.True(Logged("No se pudo leer la restricción de segundo plano"));
        Assert.True(Logged("No se pudo leer un límite de segundo plano"));
    }

    // -----------------------------------------------------------------------
    // Avisos del sistema (SystemNotifier)
    // -----------------------------------------------------------------------

    private sealed class FakeNotifications : INotificationSystem
    {
        public bool Enabled { get; set; } = true;
        public bool EnabledThrows { get; set; }
        public bool HasRuntimePermission { get; set; } = true;
        public bool Grant { get; set; } = true;
        public bool RequestThrows { get; set; }
        public bool Alarm { get; set; } = true;
        public int Channels { get; private set; }
        public List<NotificationSpec> Posted { get; } = [];
        public List<int> Cancelled { get; } = [];
        public Exception? PostThrows { get; set; }
        public bool CancelThrows { get; set; }

        public bool NotificationsEnabled() => EnabledThrows ? throw new InvalidOperationException("gestor") : Enabled;

        public Task<bool> RequestRuntimePermissionAsync() =>
            RequestThrows ? throw new InvalidOperationException("permiso") : Task.FromResult(Grant);

        public void EnsureChannels() => Channels++;

        public bool StartSosAlarm() => Alarm;

        public void Post(NotificationSpec spec)
        {
            if (PostThrows is { } ex)
                throw ex;
            Posted.Add(spec);
        }

        public void Cancel(int notificationId)
        {
            if (CancelThrows)
                throw new InvalidOperationException("quitar");
            Cancelled.Add(notificationId);
        }

        public bool IsPermissionError(Exception ex) => ex is UnauthorizedAccessException;
    }

    private static NotificationContent Sos() =>
        new("sos", EventTypes.Sos, Guid.NewGuid(), Guid.NewGuid(), "Casa", "Ana", null, null, 40, -3);

    [Fact]
    public async Task Avisos_PermisoYActivados()
    {
        var system = new FakeNotifications();
        var notifier = new SystemNotifier(system);
        Assert.True(notifier.AreEnabled);
        Assert.True(await notifier.RequestPermissionAsync());

        system.Grant = false;
        Assert.False(await notifier.RequestPermissionAsync());

        // Antes de Android 13 no se pide: vale lo que haya.
        system.HasRuntimePermission = false;
        Assert.True(await notifier.RequestPermissionAsync());

        system.HasRuntimePermission = true;
        system.RequestThrows = true;
        Assert.True(await notifier.RequestPermissionAsync());
        Assert.True(Logged("No se pudo pedir el permiso de notificaciones"));

        system.EnabledThrows = true;
        Assert.False(notifier.AreEnabled);
        Assert.True(Logged("No se pudo consultar si las notificaciones"));
    }

    [Fact]
    public void Avisos_ElSosConAlarmaVaPorSuCanalYLosFallosNoRompen()
    {
        var system = new FakeNotifications();
        var notifier = new SystemNotifier(system);
        var sos = Sos();

        notifier.Show(sos);
        var spec = Assert.Single(system.Posted);
        Assert.Equal(1, system.Channels);
        Assert.Equal(NotificationRules.ChannelSosAlarm, spec.Channel);   // Sonar en silencio: activado de serie.

        SharingState.SosLoud = false;
        notifier.Show(sos);
        Assert.Equal(NotificationRules.ChannelSos, system.Posted[1].Channel);

        system.PostThrows = new UnauthorizedAccessException("sin permiso");
        notifier.Show(sos);
        Assert.True(Logged("Aviso no mostrado: sin permiso"));
        system.PostThrows = new InvalidOperationException("roto");
        notifier.Show(sos);
        Assert.True(Logged("No se pudo mostrar un aviso"));

        notifier.Cancel(sos.EventId);
        Assert.Equal(new[] { NotificationRules.NotificationIdFor(sos.EventId) }, system.Cancelled);
        system.CancelThrows = true;
        notifier.Cancel(sos.EventId);
        Assert.True(Logged("No se pudo quitar un aviso"));
    }

    // -----------------------------------------------------------------------
    // Ciclo de vida del servicio, FCM y Firebase
    // -----------------------------------------------------------------------

    [Fact]
    public void Servicio_ArrancarYPararDesdeFuera()
    {
        Assert.True(SharingService.TryStartService(() => { }));
        Assert.False(SharingService.TryStartService(() => throw new InvalidOperationException("detrás")));
        Assert.True(Logged("No se pudo arrancar el servicio de ubicación"));

        var stops = 0;
        SharingService.TryStopService(() => stops++);
        Assert.Equal(1, stops);
        SharingService.TryStopService(() => throw new InvalidOperationException("parar"));
        Assert.True(Logged("No se pudo parar el servicio de ubicación"));
    }

    [Fact]
    public void Servicio_OnStartCommandYOnDestroy()
    {
        using var host = new AppHost();
        var system = new FakeSystem(host.Services);
        var service = new SharingService(system) { FirstCycleAfter = Timeout.InfiniteTimeSpan };
        var stops = 0;
        var started = 0;

        // Sin primer plano: se para sin arrancar nada.
        Assert.False(service.StartCommand(() => false, () => stops++, () => started++));
        Assert.Equal((1, 0), (stops, started));

        // Recreado con la compartición desactivada: también.
        Assert.False(service.StartCommand(() => true, () => stops++, () => started++));
        Assert.Equal((2, 0), (stops, started));

        SharingState.Enabled = true;
        Assert.True(service.StartCommand(() => true, () => stops++, () => started++));
        Assert.Equal((2, 1), (stops, started));
        Assert.True(service.Running);

        var removed = 0;
        service.Destroy(() => removed++);
        Assert.False(service.Running);
        Assert.Equal(1, removed);

        service.Destroy(() => throw new InvalidOperationException("notificación"));
        Assert.True(Logged("Error al cerrar el servicio de ubicación"));
    }

    [Fact]
    public async Task Fcm_ElTrabajoEsperaConTiempoMaximoYNoLanza()
    {
        var done = false;
        PushMessages.RunNow(() => { done = true; return Task.CompletedTask; }, TimeSpan.FromSeconds(5), "fallo");
        Assert.True(done);

        PushMessages.RunNow(() => throw new InvalidOperationException("sin red"), TimeSpan.FromSeconds(5), "No se pudo procesar");
        Assert.True(Logged("No se pudo procesar"));

        var never = new TaskCompletionSource();
        PushMessages.RunNow(() => never.Task, TimeSpan.FromMilliseconds(20), "Tiempo agotado");
        Assert.True(Logged("Tiempo agotado"));
        await Task.CompletedTask;
    }

    [Fact]
    public void Firebase_UnaSolaVezYSoloConfigurado()
    {
        var setup = new PushSetup();
        var inits = 0;
        setup.Run(false, () => false, () => inits++);
        Assert.False(setup.IsInitialized);

        setup.Run(true, () => false, () => throw new InvalidOperationException("valores"));
        Assert.False(setup.IsInitialized);
        Assert.True(Logged("No se pudo inicializar Firebase"));

        setup.Run(true, () => false, () => inits++);
        setup.Run(true, () => false, () => inits++);
        Assert.True(setup.IsInitialized);
        Assert.Equal(1, inits);

        var existing = new PushSetup();
        existing.Run(true, () => true, () => inits++);
        Assert.True(existing.IsInitialized);
        Assert.Equal(1, inits);
    }
}
