namespace FamilyTogether.Mobile.Services.Native;

/// <summary>El sensor de movimiento significativo del sistema, sin decidir nada (puede lanzar).</summary>
public interface IMotionTrigger
{
    /// <summary>Busca el sensor; su descripción («nombre, consumo»), o <c>null</c> si no lo hay.</summary>
    string? Find();

    /// <summary>Arma el disparo único; falso si el sistema no lo acepta.</summary>
    bool Request();

    void Cancel();
}

/// <summary>
/// La lógica del sensor de movimiento significativo (<c>Platforms\Android\SignificantMotion</c>):
/// si está armado, cuándo saltó, volver a armarlo tras cada disparo y no llenar el registro.
/// </summary>
public sealed class MotionWatch(IMotionTrigger trigger)
{
    /// <summary>Como mucho una línea de «se está moviendo» en el registro cada tanto.</summary>
    public static readonly TimeSpan LogEvery = TimeSpan.FromMinutes(10);

    private DateTimeOffset _lastLogged = DateTimeOffset.MinValue;
    private bool _found;

    public bool Available { get; private set; }

    /// <summary>Último disparo del sensor.</summary>
    public DateTimeOffset? LastMotion { get; private set; }

    /// <summary>Salta con cada disparo (llega en el hilo del sensor: el trabajo, fuera).</summary>
    public event Action<DateTimeOffset>? Moved;

    public void Start()
    {
        try
        {
            var description = trigger.Find();
            _found = description is not null;
            if (description is null)
            {
                NativeLog.Info("Sin sensor de movimiento significativo: el GPS bueno entra en el historial como antes.");
                return;
            }

            Available = Arm();
            NativeLog.Info($"Sensor de movimiento significativo: {(Available ? "activo" : "no se pudo armar")} ({description}).");
        }
        catch (Exception ex)
        {
            Available = false;
            NativeLog.Warn("No se pudo usar el sensor de movimiento significativo.", ex);
        }
    }

    public void Stop()
    {
        try
        {
            if (_found)
                trigger.Cancel();
        }
        catch (Exception)
        {
            // Nada que cancelar.
        }

        Available = false;
    }

    /// <summary>El sensor ha saltado.</summary>
    public void Triggered(DateTimeOffset now)
    {
        LastMotion = now;
        if (now - _lastLogged > LogEvery)
        {
            _lastLogged = now;
            NativeLog.Info("Movimiento significativo: el móvil se está moviendo.");
        }

        // De un solo disparo: hay que volver a armarlo.
        if (!Arm())
            Available = false;

        try
        {
            Moved?.Invoke(now);
        }
        catch (Exception ex)
        {
            NativeLog.Warn("Error al avisar del movimiento significativo.", ex);
        }
    }

    private bool Arm()
    {
        try
        {
            return _found && trigger.Request();
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo armar el sensor de movimiento significativo.", ex);
            return false;
        }
    }
}
