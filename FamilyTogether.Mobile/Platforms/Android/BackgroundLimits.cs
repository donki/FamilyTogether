using Android.App;
using Android.Content;
using Android.OS;
using Android.Runtime;
// Mismo espacio de nombres que la otra parte del registro (Services\Native\BackgroundLimits.cs).
namespace FamilyTogether.Mobile.Services.Native;

/// <summary>La lectura de los límites en Android (el registro y lo que significa, en Services\Native).</summary>
public sealed partial record BackgroundLimits
{
    /// <summary><c>LOCATION_MODE_NO_CHANGE</c>: el ahorro de batería no toca la ubicación.</summary>
    private const int LocationModeNoChange = 0;

    public static BackgroundLimits Read(Context context)
    {
        var power = (PowerManager?)context.GetSystemService(Context.PowerService);
        return From(
            OperatingSystem.IsAndroidVersionAtLeast(23) ? () => power?.IsIgnoringBatteryOptimizations(context.PackageName) ?? false : null,
            OperatingSystem.IsAndroidVersionAtLeast(28) ? () => OperatingSystem.IsAndroidVersionAtLeast(28) && IsBackgroundRestricted(context) : null,
            OperatingSystem.IsAndroidVersionAtLeast(28) ? () => power is { IsPowerSaveMode: true } && LocationPowerSaveMode(power) != LocationModeNoChange : null);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("android28.0")]
    private static bool IsBackgroundRestricted(Context context) =>
        ((ActivityManager?)context.GetSystemService(Context.ActivityService))?.IsBackgroundRestricted ?? false;

    /// <summary><c>PowerManager.getLocationPowerSaveMode()</c> (Android 9+): el binding de .NET no lo trae.</summary>
    private static int LocationPowerSaveMode(PowerManager power)
    {
        var cls = JNIEnv.GetObjectClass(power.Handle);
        try
        {
            var method = JNIEnv.GetMethodID(cls, "getLocationPowerSaveMode", "()I");
            return JNIEnv.CallIntMethod(power.Handle, method);
        }
        finally
        {
            JNIEnv.DeleteLocalRef(cls);
        }
    }
}
