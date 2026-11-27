namespace FamilyTogether.Mobile.Services.Native;

/// <summary>
/// Lo que <see cref="SharingControl"/> necesita de Android: permisos, el servicio, las posiciones del
/// sistema, los límites de segundo plano y abrir pantallas de Ajustes. Sin decidir nada; puede
/// lanzar. Lo implementa <c>Platforms\Android\LocationSharing</c>.
/// </summary>
public interface ISharingControlSystem
{
    bool HasFinePermission();

    /// <summary>En segundo plano (antes de Android 10 no existe aparte: vale la precisa).</summary>
    bool HasBackgroundPermission();

    /// <summary>Android 10+: «todo el tiempo» es un permiso aparte.</summary>
    bool HasSeparateBackgroundPermission { get; }

    /// <summary>Paso 1: el diálogo de «precisa / aproximada».</summary>
    Task RequestFinePermissionAsync();

    /// <summary>Paso 2: «Permitir todo el tiempo» (en Android 11+ abre Ajustes).</summary>
    Task RequestBackgroundPermissionAsync();

    bool ServiceRunning { get; }

    void StartService();

    void StopService();

    /// <summary>Una lectura nueva de la mejor precisión, con ese tiempo máximo, o <c>null</c>.</summary>
    Task<LocationReading?> CurrentFixAsync(TimeSpan timeout);

    /// <summary>La última conocida de cada proveedor del sistema.</summary>
    IReadOnlyList<LocationReading?> LastKnownFromProviders();

    BackgroundLimits ReadBackgroundLimits();

    /// <summary>Android 6+: existe la optimización de batería.</summary>
    bool HasBatteryOptimizations { get; }

    /// <summary>El diálogo del sistema «¿Permitir que se ejecute siempre en segundo plano?».</summary>
    bool TryOpenIgnoreBatteryRequest();

    /// <summary>La lista general de optimización de batería.</summary>
    bool TryOpenBatteryOptimizationList();

    /// <summary>La ficha de la app en Ajustes.</summary>
    bool TryOpenAppDetails();

    /// <summary>Ajustes.</summary>
    bool TryOpenSettings();

    /// <summary>Una pantalla de otra app (la del autoinicio del fabricante).</summary>
    bool TryOpenComponent(string package, string activity);

    /// <summary><c>Build.Manufacturer</c>, <c>Build.Brand</c> y la primera ABI.</summary>
    (string? Manufacturer, string? Brand, string? FirstAbi) Device { get; }
}

/// <summary>
/// <see cref="ILocationSharing"/> sin Android: los permisos en dos pasos, arrancar y parar el
/// servicio, la posición del SOS, la batería y los ajustes del fabricante.
/// </summary>
/// <remarks>
/// <para><b>Permisos en dos pasos</b> (la única forma que Android admite desde la 11): primero la
/// ubicación precisa «mientras se usa»; después, por separado, «todo el tiempo». En Android 11+
/// el segundo paso no es un diálogo: el sistema abre la página de permisos de ubicación de la app
/// en Ajustes y devuelve el resultado al volver.</para>
/// <para>Solo con la ubicación aproximada no se puede compartir (todas las lecturas pasan de
/// 25 m): se trata como <see cref="LocationPermissionState.Denied"/> y la interfaz guía a Ajustes.</para>
/// </remarks>
public sealed class SharingControl(ISharingControlSystem system) : ILocationSharing
{
    /// <summary>Tiempo máximo para una lectura fresca en el SOS.</summary>
    public static readonly TimeSpan FreshFixTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Una lectura más vieja que esto se marca como «última conocida» (stale).</summary>
    public static readonly TimeSpan FreshMaxAge = TimeSpan.FromMinutes(2);

    public bool IsRunning => system.ServiceRunning;

    // ==================================================================================
    //  Permisos
    // ==================================================================================

    public Task<LocationPermissionState> CheckPermissionAsync() => Task.FromResult(CurrentState());

    public async Task<LocationPermissionState> RequestPermissionAsync()
    {
        try
        {
            // Paso 1: precisa (Android muestra el diálogo con «precisa / aproximada»).
            if (!system.HasFinePermission())
            {
                await system.RequestFinePermissionAsync();
                if (!system.HasFinePermission())
                    return LocationPermissionState.Denied;
            }

            // Paso 2: en segundo plano (Android 10+). En 11+ abre la página de Ajustes.
            if (system.HasSeparateBackgroundPermission && !system.HasBackgroundPermission())
                await system.RequestBackgroundPermissionAsync();
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo pedir el permiso de ubicación.", ex);
        }

        return CurrentState();
    }

    private LocationPermissionState CurrentState() =>
        Autostart.PermissionState(system.HasFinePermission(), system.HasBackgroundPermission());

    // ==================================================================================
    //  Servicio
    // ==================================================================================

    public void Start()
    {
        SharingState.Enabled = true;
        SharingState.InvalidateGroups();

        if (!system.HasFinePermission())
        {
            // Queda anotado: en cuanto haya permiso y se abra la app, arranca.
            NativeLog.Warn("Start sin permiso de ubicación: el servicio no se arranca todavía.");
            return;
        }

        system.StartService();
    }

    public void Stop()
    {
        SharingState.Enabled = false;
        system.StopService();
    }

    /// <summary>
    /// Si el usuario compartía y el servicio no está vivo, lo arranca. Lo llama <c>MainActivity</c>
    /// al abrirse (app en pantalla: Android lo permite siempre).
    /// </summary>
    public void ResumeIfEnabled()
    {
        try
        {
            if (SharingState.Enabled && !system.ServiceRunning && system.HasFinePermission())
                system.StartService();
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo reanudar la compartición al abrir la app.", ex);
        }
    }

    /// <summary>
    /// Tras encender el móvil o actualizar la app (<c>BootReceiver</c>): si se compartía, vuelve a
    /// arrancar el servicio. Sin el permiso de segundo plano el servicio no recibiría nada con la app
    /// fuera de pantalla: ni se intenta, se reanudará al abrir la app.
    /// </summary>
    public static void ResumeAfterBoot(string? action, Func<bool> hasBackgroundPermission, Action startService)
    {
        try
        {
            if (!SharingState.Enabled)
                return;

            if (!hasBackgroundPermission())
            {
                NativeLog.Info("Arranque: se compartía la ubicación pero falta el permiso de segundo plano; se reanudará al abrir la app.");
                return;
            }

            NativeLog.Info($"Arranque ({action}): se reanuda la compartición de la ubicación.");
            startService();
        }
        catch (Exception ex)
        {
            NativeLog.Error("Error al reanudar la compartición tras el arranque.", ex);
        }
    }

    // ==================================================================================
    //  Posición para el SOS
    // ==================================================================================

    public async Task<(double Lat, double Lon, double Accuracy, DateTimeOffset At, bool Stale)?> GetCurrentOrLastAsync()
    {
        if (!system.HasFinePermission())
            return LastKnown();

        try
        {
            var fix = await system.CurrentFixAsync(FreshFixTimeout)
                .WaitAsync(FreshFixTimeout + TimeSpan.FromSeconds(2))
                .ConfigureAwait(false);

            if (fix is not null)
            {
                var stale = DateTimeOffset.UtcNow - fix.At > FreshMaxAge;
                return (fix.Lat, fix.Lon, fix.Accuracy ?? 0, fix.At, stale);
            }
        }
        catch (Exception ex)
        {
            // Sin GPS, en interior, tiempo agotado: se usa la última conocida con su hora.
            NativeLog.Info($"SOS sin lectura fresca: {ex.GetType().Name}: {ex.Message}");
        }

        return LastKnown();
    }

    /// <summary>La más reciente entre la del servicio y las últimas conocidas de cada proveedor.</summary>
    private (double Lat, double Lon, double Accuracy, DateTimeOffset At, bool Stale)? LastKnown()
    {
        IReadOnlyList<LocationReading?> fromProviders = [];
        try
        {
            if (system.HasFinePermission())
                fromProviders = system.LastKnownFromProviders();
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo leer la última ubicación conocida.", ex);
        }

        return Autostart.LastKnown(SharingEngine.LastFix, fromProviders);
    }

    // ==================================================================================
    //  Batería y ajustes
    // ==================================================================================

    /// <summary>
    /// Excluida de la optimización de batería <b>y</b> sin restricción de segundo plano (2026-10-15):
    /// con la app «Restringida» (Ajustes de Android o el ahorro de batería de MIUI/HyperOS), Android
    /// puede cortar la ubicación con la pantalla apagada aunque esté excluida de la optimización.
    /// </summary>
    public bool IsIgnoringBatteryOptimizations
    {
        get
        {
            try
            {
                var limits = system.ReadBackgroundLimits();
                return limits.IgnoringBatteryOptimizations && !limits.BackgroundRestricted;
            }
            catch
            {
                return false;
            }
        }
    }

    public void OpenBatteryOptimizationSettings()
    {
        if (!system.HasBatteryOptimizations)
            return;

        // Ya excluida pero «Restringida»: eso se cambia en la ficha de la app (Batería › Sin
        // restricciones; en Xiaomi, Ahorro de batería › Sin restricciones).
        if (system.ReadBackgroundLimits() is { IgnoringBatteryOptimizations: true, BackgroundRestricted: true })
        {
            OpenAppSettings();
            return;
        }

        // Algunos fabricantes quitan el diálogo directo: la lista general; si tampoco, la ficha.
        if (system.TryOpenIgnoreBatteryRequest() || system.TryOpenBatteryOptimizationList())
            return;

        OpenAppSettings();
    }

    public void OpenAppSettings()
    {
        if (!system.TryOpenAppDetails())
            system.TryOpenSettings();
    }

    // ==================================================================================
    //  Autoinicio del fabricante
    // ==================================================================================

    /// <summary>El fabricante (ver <see cref="Autostart.Detect"/>).</summary>
    private Vendor CurrentVendor
    {
        get
        {
            var (manufacturer, brand, abi) = system.Device;
            return Autostart.Detect(manufacturer, brand, abi);
        }
    }

    public string? ManufacturerAutostartHint => Autostart.Hint(CurrentVendor);

    public void OpenManufacturerAutostartSettings() =>
        Autostart.Open(CurrentVendor, system.TryOpenComponent, OpenAppSettings);
}
