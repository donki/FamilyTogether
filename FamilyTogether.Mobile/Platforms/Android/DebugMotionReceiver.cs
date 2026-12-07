#if DEBUG
using Android.Content;
using FamilyTogether.Mobile.Services.Native;

namespace FamilyTogether.Mobile.Platforms.Android;

/// <summary>
/// <b>Solo en Debug</b>: el extra que finge el sensor de movimiento significativo y la velocidad del
/// GPS (<see cref="DebugMotion"/>, con el uso por adb). En Release esta clase no existe y el
/// manifiesto no lleva el receptor.
/// </summary>
[BroadcastReceiver(Exported = true, Enabled = true)]
[global::Android.App.IntentFilter([DebugMotion.Action])]
public class DebugMotionReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        try
        {
            if (intent is null)
                return;

            bool? fakeSensor = intent.HasExtra("fake_sensor") ? intent.GetBooleanExtra("fake_sensor", false) : null;
            double? speed = intent.HasExtra("speed") ? intent.GetFloatExtra("speed", 0) : null;
            var trigger = intent.GetBooleanExtra("trigger", false);
            DebugMotion.Handle(LocationSharingForegroundService.DebugTarget, SaveFakeSensor, fakeSensor, speed, trigger, DateTimeOffset.UtcNow);
        }
        catch (Exception ex)
        {
            NativeLog.Error("Depuración: error en el extra del movimiento.", ex);
        }
    }

    internal static void SaveFakeSensor(bool on) =>
        SharedPrefsStore.Open()?.Apply(new Dictionary<string, object?> { [DebugMotion.FakeSensorKey] = on ? true : null });
}
#endif
