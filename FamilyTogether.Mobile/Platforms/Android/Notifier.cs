using Android.App;
using Android.Content;
using Android.Media;
using AndroidX.Core.App;
using FamilyTogether.Core;
using FamilyTogether.Mobile.Localization;
using FamilyTogether.Mobile.Services;
using FamilyTogether.Mobile.Services.Native;
using AndroidUri = Android.Net.Uri;

namespace FamilyTogether.Mobile.Platforms.Android;

/// <inheritdoc cref="INotifier"/>
/// <remarks>
/// <para>Qué aviso se muestra y qué hacer si falla está en <see cref="SystemNotifier"/> y
/// <see cref="NotificationPlan"/> (sin Android, probados); aquí, las llamadas al sistema.</para>
/// <para>Cinco canales separados (Mobile §10), para que el usuario pueda silenciar uno sin perder
/// los demás:</para>
/// <list type="bullet">
/// <item><c>sos</c>: importancia alta, sonido de alarma y vibración. Saltarse «No molestar» no lo
/// puede decidir la app: <c>SetBypassDnd</c> solo tiene efecto si la app tiene acceso a la política
/// de notificaciones (<c>ACCESS_NOTIFICATION_POLICY</c>, que no se pide). Lo decide el usuario en
/// Ajustes > Notificaciones > SOS > «Ignorar No molestar». Se marca igualmente al crear el canal,
/// por si el sistema lo respeta, y el aviso lleva la categoría de alarma, que muchos perfiles de
/// No molestar dejan pasar.</item>
/// <item><c>sos_alarm</c>: el SOS cuando suena la alarma de la app (<see cref="SosAlarm"/>, ajuste
/// «Sonar aunque esté en silencio»): importancia alta sin sonido ni vibración propios, con
/// «Silenciar»; descartarlo también para la alarma.</item>
/// <item><c>zones</c>: entradas y salidas de zonas, importancia normal.</item>
/// <item><c>requests</c>: solicitudes para unirse y su resolución, importancia normal.</item>
/// <item><c>service</c>: la notificación fija del servicio de ubicación, importancia baja (sin
/// sonido ni icono en la barra de estado).</item>
/// </list>
/// <para>El identificador de cada aviso sale del <c>event_id</c>: si el mismo evento llega por FCM
/// y por la consulta, se sustituye en vez de duplicarse.</para>
/// </remarks>
public sealed class Notifier() : SystemNotifier(new AndroidNotifications())
{
    /// <summary>Lo de Android para <see cref="SystemNotifier"/>: el gestor de avisos y el constructor del aviso.</summary>
    private sealed class AndroidNotifications : INotificationSystem
    {
        private static Context AppContext => global::Android.App.Application.Context;

        public bool NotificationsEnabled() => NotificationManagerCompat.From(AppContext)?.AreNotificationsEnabled() ?? false;

        public bool HasRuntimePermission => OperatingSystem.IsAndroidVersionAtLeast(33);

        public async Task<bool> RequestRuntimePermissionAsync() =>
            await MainThread.InvokeOnMainThreadAsync(Permissions.RequestAsync<Permissions.PostNotifications>) == PermissionStatus.Granted;

        public void EnsureChannels() => Notifier.EnsureChannels(AppContext);

        public bool StartSosAlarm() => SosAlarm.Start(AppContext);

        public bool IsPermissionError(Exception ex) => ex is Java.Lang.SecurityException;

        public void Cancel(int notificationId) => NotificationManagerCompat.From(AppContext)?.Cancel(notificationId);

        public void Post(NotificationSpec spec)
        {
            var context = AppContext;

            // Cada Set* del binding devuelve un Builder anulable: se llama sobre la misma variable.
            var builder = new NotificationCompat.Builder(context, spec.Channel);
            builder.SetSmallIcon(Resource.Drawable.ic_notification);
            builder.SetContentTitle(spec.Title);
            builder.SetContentText(spec.Body);
            var style = new NotificationCompat.BigTextStyle();
            style.BigText(spec.Body);
            builder.SetStyle(style);
            builder.SetAutoCancel(true);
            builder.SetContentIntent(OpenAppIntent(context, spec.Link, spec.Id));
            builder.SetWhen(Java.Lang.JavaSystem.CurrentTimeMillis());
            builder.SetShowWhen(true);
            builder.SetPriority(spec.MaxPriority ? (int)NotificationPriority.Max : (int)NotificationPriority.Default);
            builder.SetCategory(spec.Kind switch
            {
                NotificationKind.Alarm => NotificationCompat.CategoryAlarm,
                NotificationKind.Status => NotificationCompat.CategoryStatus,
                _ => NotificationCompat.CategorySocial,
            });

            if (spec.SilenceAction)
            {
                var silence = SosAlarm.SilenceIntent(context);
                builder.AddAction(0, NotificationSpec.SilenceText, silence);
                builder.SetDeleteIntent(silence);
            }
            if (spec.OwnSoundAndVibration)
            {
                // Antes de Android 8 no hay canales: sonido y vibración van en el propio aviso.
                builder.SetVibrate(NotificationPlan.SosVibration);
                builder.SetSound(RingtoneManager.GetDefaultUri(RingtoneType.Alarm));
            }

            if (builder.Build() is { } notification)
                NotificationManagerCompat.From(context)!.Notify(spec.Id, notification);
        }
    }

    /// <summary>
    /// Crea (o actualiza el nombre de) los cinco canales. Idempotente: Android solo cambia el
    /// nombre y la descripción de un canal existente; sonido, importancia y demás los manda ya el
    /// usuario.
    /// </summary>
    public static void EnsureChannels(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return;

        try
        {
            var manager = (NotificationManager?)context.GetSystemService(Context.NotificationService);
            if (manager is null)
                return;

            var channels = new List<NotificationChannel>();
            foreach (var spec in NotificationPlan.Channels)
            {
                var channel = new NotificationChannel(spec.Id, spec.Name, spec.Importance switch
                {
                    ChannelImportance.High => NotificationImportance.High,
                    ChannelImportance.Low => NotificationImportance.Low,
                    _ => NotificationImportance.Default,
                });
                if (spec.Vibration is { } vibrate)
                    channel.EnableVibration(vibrate);
                if (spec.VibrationPattern is { } pattern)
                    channel.SetVibrationPattern(pattern);
                if (spec.Lights)
                    channel.EnableLights(true);
                if (spec.PublicOnLockscreen)
                    channel.LockscreenVisibility = NotificationVisibility.Public;
                if (spec.BypassDnd)
                    channel.SetBypassDnd(true);   // Solo tiene efecto con acceso a la política; ver el resumen de la clase.
                if (spec.Sound == ChannelSound.None)
                    channel.SetSound(null, null);
                else if (spec.Sound == ChannelSound.Alarm)
                    channel.SetSound(RingtoneManager.GetDefaultUri(RingtoneType.Alarm), AlarmAttributes());
                if (spec.ShowBadge is { } badge)
                    channel.SetShowBadge(badge);
                channels.Add(channel);
            }

            manager.CreateNotificationChannels(channels);
        }
        catch (Exception ex)
        {
            NativeLog.Error("No se pudieron crear los canales de notificación.", ex);
        }
    }

    private static AudioAttributes? AlarmAttributes() =>
        new AudioAttributes.Builder()
            .SetUsage(AudioUsageKind.Alarm)!
            .SetContentType(AudioContentType.Sonification)!
            .Build();

    /// <summary>
    /// Al tocar el aviso se abre la app en ese grupo y evento: <see cref="MainActivity"/> recibe
    /// <c>familytogether://event?type=…&amp;group=…&amp;event=…</c> (con <c>&amp;lat=…&amp;lon=…</c> si el
    /// aviso trae sitio) y se lo pasa a
    /// <c>App.HandleDeepLink</c>. PendingIntent inmutable (obligatorio desde Android 12).
    /// </summary>
    private static PendingIntent? OpenAppIntent(Context context, string link, int requestCode)
    {
        var intent = new Intent(context, typeof(MainActivity));
        intent.SetAction(Intent.ActionView);
        intent.SetData(AndroidUri.Parse(link));
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop | ActivityFlags.ClearTop);

        return PendingIntent.GetActivity(context, requestCode, intent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);
    }
}
