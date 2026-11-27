namespace FamilyTogether.Mobile.Services.Native;

/// <summary>
/// Lo que Android (o el fabricante) hace con la app en segundo plano y puede cortar la posición con
/// la pantalla apagada aunque el servicio esté en primer plano. Lo lee la parte nativa
/// (<c>Platforms\Android\BackgroundLimits.cs</c>).
/// </summary>
/// <param name="IgnoringBatteryOptimizations">Excluida de la optimización de batería (Doze no la retiene).</param>
/// <param name="BackgroundRestricted">
/// Ajustes › Apps › Batería «Restringida» (Android 9+). MIUI/HyperOS lo pone así con su ahorro de
/// batería por app: entonces Android puede parar el servicio y dejar de entregar posiciones.
/// </param>
/// <param name="LocationOffWhenScreenOff">
/// El ahorro de batería del sistema está encendido y su modo de ubicación apaga el GPS (o toda la
/// ubicación, o la limita) con la pantalla apagada (<c>PowerManager.getLocationPowerSaveMode</c>).
/// </param>
public sealed partial record BackgroundLimits(bool IgnoringBatteryOptimizations, bool BackgroundRestricted, bool LocationOffWhenScreenOff)
{
    /// <summary>Todo bien: nada de esto corta la posición.</summary>
    public bool AllClear => IgnoringBatteryOptimizations && !BackgroundRestricted && !LocationOffWhenScreenOff;

    /// <summary>
    /// Junta las tres lecturas del sistema; <c>null</c> = no existe en este Android (la optimización,
    /// antes de la 6: excluida; lo demás, antes de la 9: sin límite). Una lectura que falla, como si
    /// no hubiera límite (y queda en el registro).
    /// </summary>
    public static BackgroundLimits From(Func<bool>? ignoring, Func<bool>? restricted, Func<bool>? locationOff)
    {
        var isIgnoring = ignoring is null || Safe(ignoring, false, "No se pudo leer un límite de segundo plano.");
        var isRestricted = restricted is not null && Safe(restricted, false, "No se pudo leer la restricción de segundo plano.");
        var isLocationOff = locationOff is not null && Safe(locationOff, false, "No se pudo leer un límite de segundo plano.");
        return new BackgroundLimits(isIgnoring, isRestricted, isLocationOff);
    }

    private static bool Safe(Func<bool> read, bool fallback, string warning)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            NativeLog.Warn(warning, ex);
            return fallback;
        }
    }
}
