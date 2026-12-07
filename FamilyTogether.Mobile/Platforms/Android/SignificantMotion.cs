using Android.Content;
using Android.Hardware;
using FamilyTogether.Mobile.Services.Native;

namespace FamilyTogether.Mobile.Platforms.Android;

/// <summary>
/// Sensor de movimiento significativo (<c>TYPE_SIGNIFICANT_MOTION</c>) para saber si el móvil se
/// ha movido de verdad, sin Google Play Services (ReadingPolicy, FR-010 del 2026-09-28).
/// </summary>
/// <remarks>
/// <para>Es un sensor de disparo único y de activación: lo vigila el concentrador de sensores del
/// propio chip, no la app, y solo despierta al procesador cuando detecta que el usuario cambia de
/// sitio (andar, bici, coche). Android lo exige de bajo consumo (en la práctica, décimas de mA; nada
/// comparado con el GPS). Tras cada disparo se vuelve a armar.</para>
/// <para>Si el dispositivo no lo tiene (o falla), <see cref="MotionWatch.Available"/> es falso y todo sigue como
/// antes: el GPS bueno entra en el historial sin mirar el movimiento.</para>
/// <para>En Debug se puede fingir (<c>DebugMotion</c>): un sensor que solo salta por adb.</para>
/// </remarks>
internal sealed class SignificantMotion : TriggerEventListener, IMotionTrigger
{
    private readonly Context _context;
    private SensorManager? _manager;
    private Sensor? _sensor;
#if DEBUG
    private bool _fake;
#endif

    public SignificantMotion(Context context)
    {
        _context = context;
        Watch = new MotionWatch(this);
    }

    /// <summary>Si está armado, el último disparo y el aviso de cada uno (la lógica, sin Android).</summary>
    public MotionWatch Watch { get; }

    public string? Find()
    {
#if DEBUG
        _fake = SharedPrefsStore.Open()?.GetBool(DebugMotion.FakeSensorKey, false) == true;
        if (_fake)
            return DebugMotion.FakeSensorDescription;
#endif
        _manager = (SensorManager?)_context.GetSystemService(Context.SensorService);
        _sensor = _manager?.GetDefaultSensor(SensorType.SignificantMotion);
        return _sensor is null ? null : $"{_sensor.Name}, {_sensor.Power} mA";
    }

    public bool Request()
    {
#if DEBUG
        if (_fake)
            return true;
#endif
        return _manager is not null && _sensor is not null && _manager.RequestTriggerSensor(this, _sensor);
    }

    public void Cancel()
    {
#if DEBUG
        if (_fake)
            return;
#endif
        if (_manager is not null && _sensor is not null)
            _manager.CancelTriggerSensor(this, _sensor);
    }

    public override void OnTrigger(TriggerEvent? e) => Watch.Triggered(DateTimeOffset.UtcNow);
}
