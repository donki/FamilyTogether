using FamilyTogether.Mobile.Services;
using FamilyTogether.Mobile.Services.Native;

namespace FamilyTogether.Core.Tests.Ui;

/// <summary>
/// El extra de depuración que finge el sensor de movimiento y la velocidad del GPS
/// (<see cref="DebugMotion"/>, solo Debug) y lo que pide al servicio (<see cref="SharingService.MotionRearmed"/>).
/// </summary>
public class DebugMotionTests : IDisposable
{
    private readonly MemoryStore _store = new();
    private readonly AppHost _host = new();
    private readonly List<string> _log = [];

    public DebugMotionTests()
    {
        SharingState.Store = () => _store;
        SharingState.Reset();
        SharingState.Enabled = true;
        DebugMotion.Reset();
        NativeLog.Logcat = (level, line) => { lock (_log) _log.Add($"{level} {line}"); };
    }

    public void Dispose()
    {
        DebugMotion.Reset();
        SharingState.Store = () => null;
        SharingState.Reset();
        NativeLog.Logcat = null;
        _host.Dispose();
    }

    private bool Logged(string text)
    {
        lock (_log) return _log.Any(l => l.Contains(text, StringComparison.Ordinal));
    }

    private sealed class Target(bool running = true) : IDebugMotionTarget
    {
        public List<string> Calls { get; } = [];

        public void SetFakeSensor(bool on) => Calls.Add($"sensor:{on}");

        public bool Trigger(DateTimeOffset now)
        {
            Calls.Add("trigger");
            return running;
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LaVelocidadFingidaSoloVaALasLecturasGpsSinVelocidad()
    {
        var gps = new LocationReading("gps", 41, 2, 8, null, Now);
        Assert.Same(gps, DebugMotion.Apply(gps));

        DebugMotion.Handle(null, _ => { }, null, 1.5, false, Now);
        Assert.Equal(1.5, DebugMotion.Apply(gps).Speed!.Value, 3);
        Assert.Equal(0.2, DebugMotion.Apply(gps with { Speed = 0.2 }).Speed);
        Assert.Null(DebugMotion.Apply(gps with { Provider = "network" }).Speed);
        Assert.True(Logged("1.5 m/s") || Logged("1,5 m/s"));

        DebugMotion.Handle(null, _ => { }, null, 0, false, Now);
        Assert.Null(DebugMotion.Speed);
        Assert.True(Logged("sin velocidad fingida"));
    }

    [Fact]
    public void ElSensorFingidoSeGuardaSinServicioOLoArmaElServicio()
    {
        var saved = new List<bool>();
        DebugMotion.Handle(null, saved.Add, true, null, false, Now);
        Assert.Equal([true], saved);
        Assert.True(Logged("sensor de movimiento fingido activado"));

        var target = new Target();
        DebugMotion.Handle(target, saved.Add, false, null, true, Now);
        Assert.Equal([true], saved);
        Assert.Equal(["sensor:False", "trigger"], target.Calls);
        Assert.True(Logged("salta el sensor de movimiento"));
    }

    [Fact]
    public void DispararSinServicioQuedaEnElRegistro()
    {
        DebugMotion.Handle(null, _ => { }, null, null, true, Now);
        Assert.True(Logged("no está en marcha"));

        DebugMotion.Handle(new Target(running: false), _ => { }, null, null, true, Now);
        Assert.Equal(2, _log.Count(l => l.Contains("no está en marcha", StringComparison.Ordinal)));
    }

    [Fact]
    public void AlRearmarElSensorSeProgramaLaComprobacionDeQuieto()
    {
        var system = new FakeSystem(_host.Services) { MotionAvailable = false };
        var service = new SharingService(system) { FirstCycleAfter = Timeout.InfiniteTimeSpan };

        service.MotionRearmed();
        Assert.Null(system.StillAlarm);

        service.Start();
        Assert.Null(system.StillAlarm);

        system.MotionAvailable = true;
        service.MotionRearmed();
        Assert.NotNull(system.StillAlarm);
        Assert.Equal(TrackingMode.Moving, service.Engine.Mode);
        service.Stop();
    }
}
