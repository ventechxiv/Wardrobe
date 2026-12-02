using Dalamud.Interface.ImGuiNotification;
using Dalamud.Plugin.Services;
using Wardrobe.Core.Imports;

namespace Wardrobe.Plugin;

/// <summary>In-game toasts through Dalamud's notification manager (API 15: AddNotification(Notification), verified by reflection).</summary>
internal sealed class DalamudNotifier(INotificationManager notifications, IPluginLog log) : IUserNotifier
{
    public void Notify(string title, string content, NoticeKind kind)
    {
        try
        {
            notifications.AddNotification(new Notification
            {
                Title = $"Wardrobe: {title}",
                Content = content,
                Type = kind switch
                {
                    NoticeKind.Success => NotificationType.Success,
                    NoticeKind.Warning => NotificationType.Warning,
                    NoticeKind.Error => NotificationType.Error,
                    _ => NotificationType.Info,
                },
            });
        }
        catch (Exception e)
        {
            log.Warning(e, "Could not show a notification: {Title}", title);
        }
    }
}
