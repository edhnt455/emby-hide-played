using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Model.Tasks;

namespace HidePlayed.Tasks
{
    public class ReconcileTask : IScheduledTask
    {
        public string Name => "对账已看完隐藏";

        public string Key => "HidePlayedReconcile";

        public string Description => "补上播放或入库时漏掉的电影和剧。";

        public string Category => "已看完隐藏";

        public IEnumerable<TaskTriggerInfo> GetDefaultTriggers()
        {
            return new[]
            {
                new TaskTriggerInfo
                {
                    Type = TaskTriggerInfo.TriggerDaily,
                    TimeOfDayTicks = TimeSpan.FromHours(3).Ticks
                }
            };
        }

        public Task Execute(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var host = Plugin.Instance?.Host;
            if (host == null)
            {
                progress?.Report(100);
                return Task.CompletedTask;
            }

            host.ReconcileAll(cancellationToken, progress);
            return Task.CompletedTask;
        }
    }
}
