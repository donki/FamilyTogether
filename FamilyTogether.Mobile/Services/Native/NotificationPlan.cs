using FamilyTogether.Core;

namespace FamilyTogether.Mobile.Services.Native;

/// <summary>Importancia de un canal (<c>NotificationImportance</c>).</summary>
public enum ChannelImportance
{
    Low,
    Default,
    High,
}

/// <summary>Sonido propio de un canal.</summary>
public enum ChannelSound
{
    /// <summary>No se toca: el del sistema.</summary>
    System,

    /// <summary>Sin sonido (<c>SetSound(null, null)</c>).</summary>
    None,

    /// <summary>El tono de alarma, con atributos de alarma.</summary>
    Alarm,
}

/// <summary>Categoría del aviso (<c>NotificationCompat.Category*</c>).</summary>
public enum NotificationKind
{
    Alarm,
    Status,
    Social,
}

/// <summary>
/// Un canal de avisos. Lo que es <c>null</c> (o falso) no se toca al crearlo: lo deja el sistema.
/// </summary>
public sealed record ChannelSpec(
    string Id,
    string NameKey,
    string NameFallback,
    ChannelImportance Importance,
    bool? Vibration = null,
    bool Lights = false,
    bool PublicOnLockscreen = false,
    bool BypassDnd = false,
    ChannelSound Sound = ChannelSound.System,
    bool? ShowBadge = null)
{
    /// <summary>Nombre visible (localizado, o el de reserva).</summary>
    public string Name => NotificationRules.Text(NameKey, NameFallback);

    /// <summary>Patrón de vibración propio, si vibra.</summary>
    public long[]? VibrationPattern => Vibration == true ? NotificationPlan.SosVibration : null;
}

/// <summary>Cómo se monta un aviso (lo aplica <c>Notifier.Show</c>).</summary>
/// <param name="Loud">Suena la alarma de la app (<c>SosAlarm</c>): canal sin sonido y botón «Silenciar».</param>
public sealed record NotificationSpec(int Id, string Channel, string Title, string Body, string Link, bool IsSos, bool Loud)
{
    /// <summary>Prioridad máxima (antes de Android 8, la emergente): solo el SOS.</summary>
    public bool MaxPriority => IsSos;

    public NotificationKind Kind => IsSos ? NotificationKind.Alarm
        : Channel == NotificationRules.ChannelZones ? NotificationKind.Status
        : NotificationKind.Social;

    /// <summary>«Silenciar» como botón y al descartar el aviso.</summary>
    public bool SilenceAction => Loud;

    /// <summary>
    /// Sonido de alarma y vibración en el propio aviso (antes de Android 8 no hay canales): el SOS
    /// cuando no suena la alarma de la app.
    /// </summary>
    public bool OwnSoundAndVibration => IsSos && !Loud;

    /// <summary>Texto del botón «Silenciar».</summary>
    public static string SilenceText => NotificationRules.Text("SosAlarmSilence", "Silence");
}

/// <summary>
/// La elección de canal y de botones de cada aviso, y los cinco canales (Mobile §10), sin Android.
/// Ver el resumen de <c>Notifier</c>.
/// </summary>
public static class NotificationPlan
{
    public static readonly long[] SosVibration = [0, 600, 250, 600, 250, 600];

    /// <summary>Los cinco canales, en el orden en que se crean.</summary>
    public static IReadOnlyList<ChannelSpec> Channels { get; } =
    [
        // Saltarse «No molestar» solo tiene efecto con acceso a la política; ver Notifier.
        new(NotificationRules.ChannelSos, "ChannelSos", "SOS", ChannelImportance.High,
            Vibration: true, Lights: true, PublicOnLockscreen: true, BypassDnd: true, Sound: ChannelSound.Alarm),
        // El SOS cuando suena la alarma de la app (SosAlarm): emergente y en la pantalla de
        // bloqueo, pero sin sonido ni vibración propios (los pone la alarma).
        new(NotificationRules.ChannelSosAlarm, "ChannelSosAlarm", "SOS with alarm", ChannelImportance.High,
            Vibration: false, Lights: true, PublicOnLockscreen: true, BypassDnd: true, Sound: ChannelSound.None),
        new(NotificationRules.ChannelZones, "ChannelZones", "Zones", ChannelImportance.Default),
        new(NotificationRules.ChannelRequests, "ChannelRequests", "Requests", ChannelImportance.Default),
        new(NotificationRules.ChannelService, "ChannelService", "Location sharing", ChannelImportance.Low,
            Vibration: false, Sound: ChannelSound.None, ShowBadge: false),
    ];

    /// <summary>
    /// El aviso de un evento. Con «Sonar aunque esté en silencio» (<paramref name="sosLoud"/>), el
    /// SOS arranca la alarma de la app (<paramref name="startAlarm"/>, solo entonces) y va por el
    /// canal sin sonido propio, para que no se pisen; si la alarma no arranca, canal normal.
    /// </summary>
    public static NotificationSpec ForEvent(NotificationContent content, bool sosLoud, Func<bool> startAlarm)
    {
        var (title, body) = NotificationTexts.Build(content);
        var channel = NotificationRules.ChannelFor(content.Channel);
        var id = NotificationRules.NotificationIdFor(content.EventId);
        var isSos = channel == NotificationRules.ChannelSos;

        var loud = isSos && sosLoud && startAlarm();
        if (loud)
            channel = NotificationRules.ChannelSosAlarm;

        return new NotificationSpec(id, channel, title, body, NotificationRules.EventLink(content), isSos, loud);
    }
}
