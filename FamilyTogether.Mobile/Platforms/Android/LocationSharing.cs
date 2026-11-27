using Android;
using Android.Content;
using Android.Content.PM;
using Android.Locations;
using Android.OS;
using Android.Provider;
using AndroidX.Core.Content;
using FamilyTogether.Mobile.Services;
using FamilyTogether.Mobile.Services.Native;
using AndroidUri = Android.Net.Uri;

namespace FamilyTogether.Mobile.Platforms.Android;

/// <summary>
/// Lo de Android para <see cref="SharingControl"/> (que es el <see cref="ILocationSharing"/> de la
/// app): permisos, el servicio, las posiciones del sistema y las pantallas de Ajustes, sin decidir
/// nada.
/// </summary>
public sealed class LocationSharing : ISharingControlSystem
{
    private static Context AppContext => global::Android.App.Application.Context;

    // ==================================================================================
    //  Permisos
    // ==================================================================================

    public bool HasFinePermission() => HasFinePermission(AppContext);

    public bool HasBackgroundPermission() => HasBackgroundPermission(AppContext);

    public bool HasSeparateBackgroundPermission => OperatingSystem.IsAndroidVersionAtLeast(29);

    public Task RequestFinePermissionAsync() =>
        MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.LocationWhenInUse>);

    public Task RequestBackgroundPermissionAsync() =>
        MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<BackgroundLocationPermission>);

    internal static bool HasFinePermission(Context context) =>
        ContextCompat.CheckSelfPermission(context, Manifest.Permission.AccessFineLocation) == Permission.Granted;

    /// <summary>Antes de Android 10 no existe el permiso aparte: la precisa ya vale en segundo plano.</summary>
    internal static bool HasBackgroundPermission(Context context) =>
        HasFinePermission(context) &&
        (!OperatingSystem.IsAndroidVersionAtLeast(29) ||
         ContextCompat.CheckSelfPermission(context, Manifest.Permission.AccessBackgroundLocation) == Permission.Granted);

    /// <summary>
    /// «Permitir todo el tiempo». MAUI lo pide con <c>LocationAlways</c> junto con la precisa, y
    /// Android 11+ ignora la petición si van juntas: por eso va sola, después del paso 1.
    /// </summary>
    private sealed class BackgroundLocationPermission : Permissions.BasePlatformPermission
    {
        public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
            OperatingSystem.IsAndroidVersionAtLeast(29)
                ? [(Manifest.Permission.AccessBackgroundLocation, true)]
                : [];
    }

    // ==================================================================================
    //  Servicio
    // ==================================================================================

    public bool ServiceRunning => LocationSharingForegroundService.IsRunning;

    public void StartService() => LocationSharingForegroundService.StartService(AppContext);

    public void StopService() => LocationSharingForegroundService.StopService(AppContext);

    /// <summary>Lo llama <see cref="MainActivity"/> al abrirse (ver <see cref="SharingControl.ResumeIfEnabled"/>).</summary>
    internal static void ResumeIfEnabled() => new SharingControl(new LocationSharing()).ResumeIfEnabled();

    // ==================================================================================
    //  Posiciones
    // ==================================================================================

    public async Task<LocationReading?> CurrentFixAsync(TimeSpan timeout)
    {
        var request = new GeolocationRequest(GeolocationAccuracy.Best, timeout);
        var fix = await MainThread.InvokeOnMainThreadAsync(() => Geolocation.Default.GetLocationAsync(request))
            .ConfigureAwait(false);
        return fix is null ? null : new LocationReading(null, fix.Latitude, fix.Longitude, fix.Accuracy, null, fix.Timestamp);
    }

    public IReadOnlyList<LocationReading?> LastKnownFromProviders()
    {
        var fromProviders = new List<LocationReading?>();
        if (AppContext.GetSystemService(Context.LocationService) is LocationManager manager)
        {
            foreach (var provider in manager.GetProviders(false) ?? [])
            {
                if (manager.GetLastKnownLocation(provider) is { } c)
                    fromProviders.Add(new LocationReading(c.Provider, c.Latitude, c.Longitude,
                        c.HasAccuracy ? c.Accuracy : null, null, DateTimeOffset.FromUnixTimeMilliseconds(c.Time)));
            }
        }
        return fromProviders;
    }

    // ==================================================================================
    //  Batería, ajustes y fabricante
    // ==================================================================================

    public BackgroundLimits ReadBackgroundLimits() => BackgroundLimits.Read(AppContext);

    public bool HasBatteryOptimizations => OperatingSystem.IsAndroidVersionAtLeast(23);

    public bool TryOpenIgnoreBatteryRequest() =>
        TryStart(new Intent(Settings.ActionRequestIgnoreBatteryOptimizations, AndroidUri.Parse("package:" + AppContext.PackageName)));

    public bool TryOpenBatteryOptimizationList() => TryStart(new Intent(Settings.ActionIgnoreBatteryOptimizationSettings));

    public bool TryOpenAppDetails() =>
        TryStart(new Intent(Settings.ActionApplicationDetailsSettings, AndroidUri.Parse("package:" + AppContext.PackageName)));

    public bool TryOpenSettings() => TryStart(new Intent(Settings.ActionSettings));

    public bool TryOpenComponent(string package, string activity)
    {
        var intent = new Intent();
        intent.SetComponent(new ComponentName(package, activity));
        return TryStart(intent);
    }

    public (string? Manufacturer, string? Brand, string? FirstAbi) Device =>
        (Build.Manufacturer, Build.Brand, Build.SupportedAbis?.FirstOrDefault());

    /// <summary>
    /// Abre una pantalla desde la actividad visible o, si no la hay, desde el contexto de la app en
    /// una tarea nueva. Devuelve falso si no existe o no es accesible.
    /// </summary>
    private static bool TryStart(Intent intent)
    {
        try
        {
            var activity = Microsoft.Maui.ApplicationModel.Platform.CurrentActivity;
            if (activity is not null)
            {
                activity.StartActivity(intent);
            }
            else
            {
                intent.AddFlags(ActivityFlags.NewTask);
                AppContext.StartActivity(intent);
            }
            return true;
        }
        catch (ActivityNotFoundException)
        {
            return false;
        }
        catch (Java.Lang.SecurityException)
        {
            // Pantalla del fabricante no exportada en esta versión.
            return false;
        }
        catch (Exception ex)
        {
            NativeLog.Warn($"No se pudo abrir {intent.Component?.ClassName ?? intent.Action}.", ex);
            return false;
        }
    }
}
