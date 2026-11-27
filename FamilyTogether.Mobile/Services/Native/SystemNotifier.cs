using FamilyTogether.Core;

namespace FamilyTogether.Mobile.Services.Native;

/// <summary>Los avisos del sistema (Android), sin decidir nada; puede lanzar.</summary>
public interface INotificationSystem
{
    /// <summary>El usuario tiene activadas las notificaciones de la app.</summary>
    bool NotificationsEnabled();

    /// <summary>Android 13+: hay que pedir el permiso de notificaciones.</summary>
    bool HasRuntimePermission { get; }

    /// <summary>Pide el permiso de notificaciones; verdadero si lo concede.</summary>
    Task<bool> RequestRuntimePermissionAsync();

    /// <summary>Crea (o pone al día) los canales de <see cref="NotificationPlan.Channels"/>.</summary>
    void EnsureChannels();

    /// <summary>Empieza a sonar la alarma SOS de la app; falso si no arranca.</summary>
    bool StartSosAlarm();

    /// <summary>Monta y muestra el aviso.</summary>
    void Post(NotificationSpec spec);

    void Cancel(int notificationId);

    /// <summary>La excepción es la de falta de permiso (<c>Java.Lang.SecurityException</c>).</summary>
    bool IsPermissionError(Exception ex);
}

/// <inheritdoc cref="INotifier"/>
/// <remarks>
/// Sin Android: qué aviso se muestra (<see cref="NotificationPlan"/>), el permiso y qué hacer si algo
/// falla (nunca lanza). Lo de Android lo pone <c>Platforms\Android\Notifier</c>.
/// </remarks>
public class SystemNotifier(INotificationSystem system) : INotifier
{
    public bool AreEnabled
    {
        get
        {
            try
            {
                return system.NotificationsEnabled();
            }
            catch (Exception ex)
            {
                NativeLog.Warn("No se pudo consultar si las notificaciones están activadas.", ex);
                return false;
            }
        }
    }

    public async Task<bool> RequestPermissionAsync()
    {
        try
        {
            if (!system.HasRuntimePermission)
                return AreEnabled;

            return await system.RequestRuntimePermissionAsync() && AreEnabled;
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo pedir el permiso de notificaciones.", ex);
            return AreEnabled;
        }
    }

    public void Show(NotificationContent content)
    {
        try
        {
            system.EnsureChannels();
            system.Post(NotificationPlan.ForEvent(content, SharingState.SosLoud, system.StartSosAlarm));
        }
        catch (Exception ex) when (system.IsPermissionError(ex))
        {
            // Permiso de notificaciones retirado: no hay nada que mostrar ni que romper.
            NativeLog.Warn("Aviso no mostrado: sin permiso de notificaciones.", ex);
        }
        catch (Exception ex)
        {
            NativeLog.Error("No se pudo mostrar un aviso.", ex);
        }
    }

    public void Cancel(Guid eventId)
    {
        try
        {
            system.Cancel(NotificationRules.NotificationIdFor(eventId));
        }
        catch (Exception ex)
        {
            NativeLog.Warn("No se pudo quitar un aviso.", ex);
        }
    }
}
