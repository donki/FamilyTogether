#if DEBUG
namespace FamilyTogether.Mobile.Services.Native;

/// <summary>Lo que el extra de depuración del movimiento toca del servicio (lo da <c>LocationSharingForegroundService</c>).</summary>
public interface IDebugMotionTarget
{
    /// <summary>Guarda si se finge el sensor y, si el servicio está en marcha, vuelve a armarlo.</summary>
    void SetFakeSensor(bool on);

    /// <summary>Hace saltar el sensor de movimiento significativo, como si el móvil echara a andar.</summary>
    /// <returns>Falso si el servicio no está en marcha.</returns>
    bool Trigger(DateTimeOffset now);
}

/// <summary>
/// <b>Solo en Debug</b> (2026-12-06): finge el sensor de movimiento significativo y la velocidad del
/// GPS para probar por adb, con el proveedor de prueba, lo que solo pasa andando de verdad: la
/// posición con la pantalla apagada y en Doze, la cola sin red, el reintento y la vuelta de la red.
/// </summary>
/// <remarks>
/// <para>El proveedor de prueba (<c>cmd location providers set-test-provider-location</c>) no da
/// velocidad, y el sensor de movimiento significativo no salta por adb (los emuladores ni lo
/// tienen): a los 5 min del arranque el servicio pasaba a «quieto» y las lecturas falsas no se
/// enviaban.</para>
/// <para>Se maneja con un broadcast al receptor <c>DebugMotionReceiver</c>, que no existe en Release:</para>
/// <code>
/// adb shell am broadcast -a com.socratic.familytogether.debug.MOTION -p com.socratic.familytogether \
///     [--ez fake_sensor true|false] [--ef speed 1.5] [--ez trigger true]
/// </code>
/// <list type="bullet">
/// <item><c>fake_sensor</c>: el servicio usa un sensor de mentira (en lugar del real, si lo hay) que
/// solo salta con <c>trigger</c>. Se guarda: vale también tras reiniciar el servicio.</item>
/// <item><c>speed</c>: m/s que se ponen a las lecturas GPS que llegan sin velocidad (0 lo quita).
/// Solo en memoria.</item>
/// <item><c>trigger</c>: salta el sensor ahora.</item>
/// </list>
/// </remarks>
public static class DebugMotion
{
    public const string Action = "com.socratic.familytogether.debug.MOTION";

    /// <summary>Clave en las preferencias del servicio (<see cref="SharingState.PrefsName"/>).</summary>
    public const string FakeSensorKey = "debug_fake_motion_sensor";

    /// <summary>Lo que sale en el registro al armar el sensor de mentira.</summary>
    public const string FakeSensorDescription = "sensor de prueba de depuración, 0 mA";

    /// <summary>Velocidad fingida en m/s, o <c>null</c>.</summary>
    public static double? Speed { get; private set; }

    /// <summary>La lectura con la velocidad fingida, si es del GPS y no trae la suya.</summary>
    public static LocationReading Apply(LocationReading reading) =>
        Speed is { } speed && reading.Speed is null &&
        string.Equals(reading.Provider, LocationPlan.GpsProvider, StringComparison.OrdinalIgnoreCase)
            ? reading with { Speed = speed }
            : reading;

    /// <summary>Lo que pide el broadcast, en este orden: sensor, velocidad, disparo.</summary>
    /// <param name="target">El servicio; <c>null</c> si no está en marcha (el sensor se guarda igual con <paramref name="saveFakeSensor"/>).</param>
    public static void Handle(IDebugMotionTarget? target, Action<bool> saveFakeSensor, bool? fakeSensor, double? speed, bool trigger, DateTimeOffset now)
    {
        if (fakeSensor is { } on)
        {
            if (target is null)
                saveFakeSensor(on);
            else
                target.SetFakeSensor(on);
            NativeLog.Info($"Depuración: sensor de movimiento fingido {(on ? "activado" : "desactivado")}.");
        }

        if (speed is { } s)
        {
            Speed = s > 0 ? s : null;
            NativeLog.Info(Speed is { } v
                ? $"Depuración: las lecturas GPS sin velocidad llevan {v:F1} m/s."
                : "Depuración: sin velocidad fingida.");
        }

        if (trigger)
        {
            if (target?.Trigger(now) == true)
                NativeLog.Info("Depuración: salta el sensor de movimiento.");
            else
                NativeLog.Warn("Depuración: el servicio de ubicación no está en marcha; el sensor no puede saltar.");
        }
    }

    /// <summary>Para las pruebas.</summary>
    internal static void Reset() => Speed = null;
}
#endif
