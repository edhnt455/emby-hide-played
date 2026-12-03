using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using HidePlayed.Patches;
using HidePlayed.Rules;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Events;
using MediaBrowser.Model.Logging;

namespace HidePlayed.Host
{
    internal sealed partial class PluginHost : IDisposable
    {
        private readonly ILibraryManager _library;
        private readonly IUserManager _users;
        private readonly IUserDataManager _userData;
        private readonly ILogger _logger;
        private readonly object _gate = new object();
        private readonly ConcurrentDictionary<string, byte> _pending = new ConcurrentDictionary<string, byte>();
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private Thread _worker;
        private int _started;
        private volatile bool _stop;

        public PluginHost(
            ILibraryManager library,
            IUserManager users,
            IUserDataManager userData,
            ILogger logger)
        {
            _library = library;
            _users = users;
            _userData = userData;
            _logger = logger;
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) == 1)
            {
                return;
            }

            _logger.Info("已看完隐藏已启动。");
            HarmonyInstaller.Install(_logger);
            Subscribe();
            lock (_gate)
            {
                WriteGuard.Run(RebuildIndex);
            }

            _worker = new Thread(Loop)
            {
                IsBackground = true,
                Name = "已看完隐藏"
            };
            _worker.Start();
            if (Configuration.Enabled)
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        ReconcileAll(CancellationToken.None, null);
                    }
                    catch (Exception ex)
                    {
                        _logger.ErrorException("启动对账失败。", ex);
                    }
                });
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _started, 0) == 0)
            {
                return;
            }

            _stop = true;
            _signal.Set();
            Unsubscribe();
            _worker?.Join(TimeSpan.FromSeconds(5));
            _worker = null;
            HarmonyInstaller.Remove();
            _logger.Info("已看完隐藏已停止，隐藏标签保留。");
        }

        public void ReconcileAll(CancellationToken cancellationToken, IProgress<double> progress)
        {
            var config = Configuration;
            if (!config.Enabled)
            {
                _logger.Info("总开关是关的，跳过对账。");
                progress?.Report(100);
                return;
            }

            var users = config.Users ?? Array.Empty<UserLibraryScope>();
            lock (_gate)
            {
                WriteGuard.Run(() =>
                {
                    if (users.Length == 0)
                    {
                        progress?.Report(100);
                        return;
                    }

                    for (var index = 0; index < users.Length; index++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            ReconcileUserCore(users[index].UserId, cancellationToken);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            _logger.ErrorException("对账用户 {0} 失败。", ex, users[index].UserId);
                        }

                        progress?.Report(100d * (index + 1) / users.Length);
                    }
                });
            }
        }

        public void SaveSettings(bool enabled, UserLibraryScope[] users)
        {
            var nextUsers = users ?? Array.Empty<UserLibraryScope>();
            lock (_gate)
            {
                var config = Configuration;
                var before = Snapshot(config.Enabled, config.Users);
                var after = Snapshot(enabled, nextUsers);
                var plan = SettingsPlan.Between(before, after);
                config.Enabled = enabled;
                config.Users = nextUsers;
                Plugin.Instance.SaveConfiguration();
                WriteGuard.Run(() => ApplyPlan(plan, CancellationToken.None));
            }
        }

        public ListedItems ListRows()
        {
            lock (_gate)
            {
                return WriteGuard.Run(() => ListRowsCore());
            }
        }

        public string Restore(Guid userId, Guid itemId)
        {
            lock (_gate)
            {
                return WriteGuard.Run(() => RestoreCore(userId, itemId));
            }
        }

        public string Rehide(Guid userId, Guid itemId)
        {
            lock (_gate)
            {
                return WriteGuard.Run(() => RehideCore(userId, itemId));
            }
        }

        public LibraryChoice[] Libraries(Guid userId)
        {
            var user = userId == Guid.Empty ? null : _users.GetUserById(userId);
            if (user == null)
            {
                return Array.Empty<LibraryChoice>();
            }

            return ToLibraryChoices(_library.GetVirtualFolders(user, false, CancellationToken.None));
        }

        private LibraryChoice[] ToLibraryChoices(IReadOnlyList<MediaBrowser.Model.Entities.VirtualFolderInfo> folders)
        {
            if (folders == null)
            {
                return Array.Empty<LibraryChoice>();
            }

            var choices = new List<LibraryChoice>();
            foreach (var folder in folders)
            {
                var id = ResolveLibraryId(folder);
                if (id == Guid.Empty)
                {
                    continue;
                }

                choices.Add(new LibraryChoice
                {
                    Id = id,
                    Label = LibraryLabel(folder)
                });
            }

            return choices.ToArray();
        }

        private void Loop()
        {
            while (!_stop)
            {
                _signal.WaitOne(TimeSpan.FromSeconds(2));
                if (_stop)
                {
                    break;
                }

                FlushQueue();
            }
        }

        private void FlushQueue()
        {
            var keys = new List<string>(_pending.Keys);
            if (keys.Count == 0)
            {
                return;
            }

            foreach (var key in keys)
            {
                _pending.TryRemove(key, out _);
            }

            lock (_gate)
            {
                WriteGuard.Run(() =>
                {
                    foreach (var key in keys)
                    {
                        if (_stop)
                        {
                            return;
                        }

                        try
                        {
                            Dispatch(key);
                        }
                        catch (Exception ex)
                        {
                            _logger.ErrorException("处理 {0} 失败。", ex, key);
                        }
                    }
                });
            }
        }

        private void Dispatch(string key)
        {
            var parts = key.Split(':');
            if (parts.Length < 2)
            {
                return;
            }

            switch (parts[0])
            {
                case "user":
                    if (Guid.TryParseExact(parts[1], "N", out var userId))
                    {
                        ReconcileUserCore(userId, CancellationToken.None);
                    }

                    break;
                case "item":
                    if (parts.Length >= 3
                        && Guid.TryParseExact(parts[1], "N", out var itemUser)
                        && long.TryParse(parts[2], out var itemInternal))
                    {
                        ApplyItemCore(itemUser, itemInternal);
                    }

                    break;
                case "drop":
                    if (parts.Length >= 3
                        && Guid.TryParseExact(parts[1], "N", out var itemId)
                        && long.TryParse(parts[2], out var seriesInternal))
                    {
                        DropItemCore(itemId, seriesInternal);
                    }

                    break;
                case "forget":
                    if (parts.Length >= 3
                        && Guid.TryParseExact(parts[1], "N", out var forgetUser)
                        && long.TryParse(parts[2], out var forgetInternal))
                    {
                        ForgetUserCore(forgetUser, forgetInternal);
                    }

                    break;
            }
        }

        private void Enqueue(string key)
        {
            if (_pending.TryAdd(key, 0))
            {
                _signal.Set();
            }
        }

        private void Subscribe()
        {
            _userData.UserDataSaved += OnUserDataSaved;
            _library.ItemAdded += OnItemChanged;
            _library.ItemUpdated += OnItemChanged;
            _library.ItemRemoved += OnItemRemoved;
            _users.UserDeleted += OnUserDeleted;
        }

        private void Unsubscribe()
        {
            _userData.UserDataSaved -= OnUserDataSaved;
            _library.ItemAdded -= OnItemChanged;
            _library.ItemUpdated -= OnItemChanged;
            _library.ItemRemoved -= OnItemRemoved;
            _users.UserDeleted -= OnUserDeleted;
        }

        private void OnUserDataSaved(object sender, UserDataSaveEventArgs args)
        {
            if (WriteGuard.IsWriting || !IsMasterOn() || args?.User == null || args.Item == null)
            {
                return;
            }

            if (!IsUserEnabled(args.User.Id))
            {
                return;
            }

            var target = ResolveTarget(args.Item);
            if (target == null)
            {
                return;
            }

            Enqueue(ItemKey(args.User.Id, target.InternalId));
        }

        private void OnItemChanged(object sender, ItemChangeEventArgs args)
        {
            if (WriteGuard.IsWriting || !IsMasterOn() || args?.Item == null)
            {
                return;
            }

            var target = ResolveTarget(args.Item);
            if (target == null)
            {
                return;
            }

            foreach (var userId in EnabledUserIds())
            {
                Enqueue(ItemKey(userId, target.InternalId));
            }
        }

        private void OnItemRemoved(object sender, ItemChangeEventArgs args)
        {
            if (WriteGuard.IsWriting || args?.Item == null)
            {
                return;
            }

            if (args.Item is Movie || args.Item is Series)
            {
                Enqueue(DropKey(args.Item.Id, args.Item.InternalId));
                return;
            }

            if (!IsMasterOn() || !(args.Item is Episode))
            {
                return;
            }

            var target = ResolveTarget(args.Item);
            if (target == null)
            {
                return;
            }

            foreach (var userId in EnabledUserIds())
            {
                Enqueue(ItemKey(userId, target.InternalId));
            }
        }

        private void OnUserDeleted(object sender, GenericEventArgs<User> args)
        {
            if (WriteGuard.IsWriting || args?.Argument == null)
            {
                return;
            }

            Enqueue(ForgetKey(args.Argument.Id, args.Argument.InternalId));
        }

        private BaseItem ResolveTarget(BaseItem item)
        {
            if (item is Movie || item is Series)
            {
                return item;
            }

            if (item is Episode episode)
            {
                if (episode.Series != null)
                {
                    return episode.Series;
                }

                if (episode.SeriesId > 0)
                {
                    return _library.GetItemById(episode.SeriesId);
                }
            }

            return null;
        }

        private static string ItemKey(Guid userId, long itemInternalId)
        {
            return "item:" + userId.ToString("N") + ":" + itemInternalId.ToString();
        }

        private static string DropKey(Guid itemId, long itemInternalId)
        {
            return "drop:" + itemId.ToString("N") + ":" + itemInternalId.ToString();
        }

        private static string ForgetKey(Guid userId, long userInternalId)
        {
            return "forget:" + userId.ToString("N") + ":" + userInternalId.ToString();
        }

        private PluginConfiguration Configuration => Plugin.Instance.Configuration;

        private bool IsMasterOn()
        {
            return Configuration.Enabled;
        }

        private bool IsUserEnabled(Guid userId)
        {
            return LibraryIdsOf(userId) != null;
        }

        private IEnumerable<Guid> EnabledUserIds()
        {
            var users = Configuration.Users ?? Array.Empty<UserLibraryScope>();
            var seen = new HashSet<Guid>();
            for (var index = users.Length - 1; index >= 0; index--)
            {
                var userId = users[index].UserId;
                if (userId != Guid.Empty && seen.Add(userId))
                {
                    yield return userId;
                }
            }
        }

        private Guid[] LibraryIdsOf(Guid userId)
        {
            var users = Configuration.Users ?? Array.Empty<UserLibraryScope>();
            Guid[] found = null;
            foreach (var user in users)
            {
                if (user.UserId == userId)
                {
                    found = user.LibraryIds ?? Array.Empty<Guid>();
                }
            }

            return found;
        }

        private static SettingsSnapshot Snapshot(bool enabled, UserLibraryScope[] users)
        {
            var list = new List<UserLibraries>();
            if (users != null)
            {
                foreach (var user in users)
                {
                    list.Add(new UserLibraries(user.UserId, user.LibraryIds));
                }
            }

            return new SettingsSnapshot(enabled, list);
        }
    }

    internal sealed class LibraryChoice
    {
        public Guid Id { get; set; }

        public string Label { get; set; }
    }

    internal sealed class ListedItem
    {
        public Guid UserId { get; set; }

        public string UserName { get; set; }

        public Guid ItemId { get; set; }

        public string Name { get; set; }

        public string Kind { get; set; }

        public int? Year { get; set; }

        public string Library { get; set; }

        public bool Hidden { get; set; }
    }

    internal sealed class ListedItems
    {
        public ListedItem[] Rows { get; set; } = Array.Empty<ListedItem>();

        public int Total { get; set; }
    }
}
