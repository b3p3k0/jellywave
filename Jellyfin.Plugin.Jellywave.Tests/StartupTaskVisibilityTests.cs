using System.Linq;
using Jellyfin.Plugin.Jellywave.Channels;
using Jellyfin.Plugin.Jellywave.Web;
using MediaBrowser.Model.Tasks;
using Xunit;

namespace Jellyfin.Plugin.Jellywave.Tests;

/// <summary>
/// HI, card T1: Jellywave's startup tasks run at every start but stay out of Dashboard → Scheduled Tasks. Hidden is a
/// listing flag only; a disabled task would not run (Jellyfin 12.4 ScheduledTaskWorker skips !IsEnabled), so both must
/// stay enabled. Every IScheduledTask in the plugin must declare it, so a new one has to choose. WebUiStartupTask's values
/// are checked here; TileImageStartupTask's in TileImageRefreshTests (it needs that file's fakes to be built).
/// </summary>
public class StartupTaskVisibilityTests
{
    [Fact]
    public void Every_plugin_task_declares_its_visibility_and_the_station_page_task_is_hidden()
    {
        var tasks = typeof(Plugin).Assembly.GetTypes()
            .Where(t => typeof(IScheduledTask).IsAssignableFrom(t) && !t.IsAbstract)
            .OrderBy(t => t.Name)
            .ToArray();

        Assert.Equal(new[] { typeof(TileImageStartupTask), typeof(WebUiStartupTask) }, tasks);
        foreach (var type in tasks)
        {
            Assert.True(typeof(IConfigurableScheduledTask).IsAssignableFrom(type), type.Name + " must say whether it is hidden");
        }

        var webUi = new WebUiStartupTask(Microsoft.Extensions.Logging.Abstractions.NullLogger<WebUiStartupTask>.Instance);
        Assert.True(webUi.IsHidden);
        Assert.True(webUi.IsEnabled);
        Assert.Equal(TaskTriggerInfoType.StartupTrigger, Assert.Single(webUi.GetDefaultTriggers()).Type);
    }
}
