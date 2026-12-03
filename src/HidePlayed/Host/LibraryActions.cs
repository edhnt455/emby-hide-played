using System;
using System.Collections.Generic;
using System.Threading;
using HidePlayed.Patches;
using HidePlayed.Rules;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Querying;

namespace HidePlayed.Host
{
    internal sealed partial class PluginHost
    {
        private const int UpdateChunk = 200;
        private const int ListCap = 500;

        public void Uninstall()
        {
            _stop = true;
            _pending.Clear();
            lock (_gate)
            {
                WriteGuard.Run(() =>
                {
                    var removed = StripOwnedTags(null, CancellationToken.None);
                    var accounts = AllUsers();
                    foreach (var account in accounts)
                    {
                        RemoveOwnedBlockedTags(account);
                        HiddenSeriesIndex.Clear(account.InternalId);
                    }

                    var config = Configuration;
                    config.Enabled = false;
                    config.Users = Array.Empty<UserLibraryScope>();
                    config.Keeps = Array.Empty<KeepVisibleRecord>();
                    Plugin.Instance.SaveConfiguration();
                    _logger.Info("卸载时清除了 {0} 个项目上的隐藏标签，并删掉保留记录。", removed);
                });
            }
        }

        public UserAccount[] Accounts()
        {
            var users = AllUsers();
            var accounts = new List<UserAccount>(users.Length);
            foreach (var user in users)
            {
                accounts.Add(new UserAccount
                {
                    Id = user.Id,
                    Name = string.IsNullOrEmpty(user.Name) ? user.Id.ToString("D") : user.Name
                });
            }

            accounts.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.Ordinal));
            return accounts.ToArray();
        }

        private void ApplyPlan(SettingsPlan plan, CancellationToken cancellationToken)
        {
            foreach (var userId in plan.ClearUsers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    ClearUserCore(userId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.ErrorException("清除用户 {0} 的隐藏标签失败。", ex, userId);
                }
            }

            foreach (var userId in plan.ReconcileUsers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    ReconcileUserCore(userId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.ErrorException("对账用户 {0} 失败。", ex, userId);
                }
            }
        }

        private void ReconcileUserCore(Guid userId, CancellationToken cancellationToken)
        {
            if (!Configuration.Enabled)
            {
                return;
            }

            var user = _users.GetUserById(userId);
            if (user == null)
            {
                ForgetUserCore(userId, 0);
                return;
            }

            var tag = TagNames.ForUser(user.Id);
            var policy = _users.GetUserPolicy(user);
            if (policy != null && policy.IsTagBlockingModeInclusive)
            {
                // 这个模式把阻止标签当成白名单，写进去会把库反转成只剩带标签的项目。
                _logger.Warn("用户 {0} 的标签模式是「仅允许以下标签」，已跳过隐藏并清除本插件标签。", user.Name);
                RemoveBlockedTag(user, tag);
                var inclusiveCleared = StripOwnedTags(tag, cancellationToken);
                HiddenSeriesIndex.Clear(user.InternalId);
                _logger.Info("用户 {0}：隐藏 0，解除 {1}，保留 0。", user.Name, inclusiveCleared);
                return;
            }

            AddBlockedTag(user, tag);
            var libraryIds = LibraryIdsOf(user.Id) ?? Array.Empty<Guid>();
            var inScope = ItemsInLibraries(libraryIds, cancellationToken);
            var items = new Dictionary<long, BaseItem>(inScope);
            foreach (var tagged in FindTagged(tag, cancellationToken))
            {
                if (!items.ContainsKey(tagged.InternalId))
                {
                    items.Add(tagged.InternalId, tagged);
                }
            }

            var keeps = new List<ItemKeep>(ReadKeeps());
            var keepsChanged = false;
            var changed = new List<BaseItem>();
            var hiddenSeries = new List<long>();
            var hidden = 0;
            var cleared = 0;
            var kept = 0;
            foreach (var item in items.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!(item is Movie) && !(item is Series))
                {
                    continue;
                }

                var scoped = inScope.ContainsKey(item.InternalId);
                var hadTag = TagEdits.Contains(item.Tags, tag);
                var decision = Judge(user, item, keeps, scoped, cancellationToken);
                if (decision.DropKeep && DropKeep(keeps, user.Id, item.Id))
                {
                    keepsChanged = true;
                    decision = Judge(user, item, keeps, scoped, cancellationToken);
                }

                if (decision.Hide)
                {
                    hidden++;
                }
                else if (hadTag)
                {
                    cleared++;
                }

                if (!decision.Hide && scoped && KeepRecords.Contains(keeps, user.Id, item.Id))
                {
                    kept++;
                }

                TrySetTag(item, tag, decision.Hide, changed);
                if (decision.Hide && item is Series)
                {
                    hiddenSeries.Add(item.InternalId);
                }
            }

            if (keepsChanged)
            {
                StoreKeeps(keeps);
            }

            UpdateChanged(changed, cancellationToken);
            HiddenSeriesIndex.Replace(user.InternalId, hiddenSeries);
            _logger.Info("用户 {0}：隐藏 {1}，解除 {2}，保留 {3}。", user.Name, hidden, cleared, kept);
        }

        private void ApplyItemCore(Guid userId, long itemInternalId)
        {
            if (!Configuration.Enabled)
            {
                return;
            }

            var libraryIds = LibraryIdsOf(userId);
            if (libraryIds == null)
            {
                return;
            }

            var user = _users.GetUserById(userId);
            var item = ResolveTarget(_library.GetItemById(itemInternalId));
            if (user == null || item == null)
            {
                return;
            }

            var tag = TagNames.ForUser(user.Id);
            var policy = _users.GetUserPolicy(user);
            if (policy != null && policy.IsTagBlockingModeInclusive)
            {
                RemoveBlockedTag(user, tag);
                if (TrySetTag(item, tag, false, out var stripped) && stripped)
                {
                    UpdateChanged(new List<BaseItem> { item }, CancellationToken.None);
                }

                if (item is Series)
                {
                    HiddenSeriesIndex.Set(user.InternalId, item.InternalId, false);
                }

                return;
            }

            var keeps = new List<ItemKeep>(ReadKeeps());
            var scoped = InScope(item, libraryIds);
            var hadTag = TagEdits.Contains(item.Tags, tag);
            var decision = Judge(user, item, keeps, scoped, CancellationToken.None);
            var keepsChanged = false;
            if (decision.DropKeep && DropKeep(keeps, user.Id, item.Id))
            {
                keepsChanged = true;
                decision = Judge(user, item, keeps, scoped, CancellationToken.None);
            }

            if (decision.Hide)
            {
                AddBlockedTag(user, tag);
            }

            var tagChanged = false;
            if (TrySetTag(item, tag, decision.Hide, out var changed) && changed)
            {
                tagChanged = true;
                UpdateChanged(new List<BaseItem> { item }, CancellationToken.None);
            }

            if (keepsChanged)
            {
                StoreKeeps(keeps);
            }

            if (item is Series)
            {
                HiddenSeriesIndex.Set(user.InternalId, item.InternalId, decision.Hide);
            }

            if (tagChanged || keepsChanged)
            {
                _logger.Info(
                    "用户 {0} 的 {1}：{2}。",
                    user.Name,
                    item.Name,
                    decision.Hide ? "已隐藏" : hadTag || keepsChanged ? "已显示" : "没有变化");
            }
        }

        private void ClearUserCore(Guid userId, CancellationToken cancellationToken)
        {
            var tag = TagNames.ForUser(userId);
            var user = _users.GetUserById(userId);
            if (user != null)
            {
                RemoveBlockedTag(user, tag);
            }

            var removed = StripOwnedTags(tag, cancellationToken);
            if (user != null)
            {
                HiddenSeriesIndex.Clear(user.InternalId);
            }

            _logger.Info("已清除用户 {0} 的隐藏标签 {1} 项。保留记录留着。", user?.Name ?? userId.ToString(), removed);
        }

        private void ForgetUserCore(Guid userId, long userInternalId)
        {
            ClearUserCore(userId, CancellationToken.None);
            var keeps = ReadKeeps();
            var next = KeepRecords.RemoveUser(keeps, userId);
            if (next.Length != keeps.Length)
            {
                StoreKeeps(next);
            }

            if (userInternalId > 0)
            {
                HiddenSeriesIndex.Clear(userInternalId);
            }

            _logger.Info("用户 {0} 已删除，隐藏标签和保留记录已清掉。", userId);
        }

        private void DropItemCore(Guid itemId, long itemInternalId)
        {
            var keeps = ReadKeeps();
            var next = KeepRecords.RemoveItem(keeps, itemId);
            if (next.Length != keeps.Length)
            {
                StoreKeeps(next);
                _logger.Info("项目 {0} 已删除，保留记录已去掉。", itemId);
            }

            if (itemInternalId > 0)
            {
                HiddenSeriesIndex.RemoveSeries(itemInternalId);
            }
        }

        private string RestoreCore(Guid userId, Guid itemId)
        {
            var item = _library.GetItemById(itemId);
            if (!(item is Movie) && !(item is Series))
            {
                StoreKeeps(KeepRecords.Remove(ReadKeeps(), userId, itemId));
                return "这个项目已经不在库里，保留记录已去掉。";
            }

            StoreKeeps(KeepRecords.Add(ReadKeeps(), userId, itemId));
            var user = _users.GetUserById(userId);
            if (user != null)
            {
                var tag = TagNames.ForUser(user.Id);
                if (TrySetTag(item, tag, false, out var changed) && changed)
                {
                    UpdateChanged(new List<BaseItem> { item }, CancellationToken.None);
                }

                if (item is Series)
                {
                    HiddenSeriesIndex.Set(user.InternalId, item.InternalId, false);
                }
            }

            _logger.Info("已恢复 {0}，播放记录保留。", item.Name);
            return "已恢复，播放记录还在，并留在库里。";
        }

        private string RehideCore(Guid userId, Guid itemId)
        {
            var keeps = new List<ItemKeep>(KeepRecords.Remove(ReadKeeps(), userId, itemId));
            StoreKeeps(keeps);
            var item = _library.GetItemById(itemId);
            var user = _users.GetUserById(userId);
            if (user == null || (!(item is Movie) && !(item is Series)))
            {
                return "已取消保留。";
            }

            if (!Configuration.Enabled || LibraryIdsOf(userId) == null)
            {
                _logger.Info("已取消 {0} 的保留。总开关或用户未启用，先不隐藏。", item.Name);
                return "已取消保留。总开关或这个用户没启用，暂时不会隐藏。";
            }

            var policy = _users.GetUserPolicy(user);
            if (policy != null && policy.IsTagBlockingModeInclusive)
            {
                _logger.Warn("用户 {0} 的标签模式是「仅允许以下标签」，不能隐藏 {1}。", user.Name, item.Name);
                return "这个用户开了「仅允许以下标签」，不能用隐藏标签。";
            }

            var scoped = InScope(item, LibraryIdsOf(userId));
            var decision = Judge(user, item, keeps, scoped, CancellationToken.None);
            if (!decision.Hide)
            {
                var tag = TagNames.ForUser(user.Id);
                if (TrySetTag(item, tag, false, out var changed) && changed)
                {
                    UpdateChanged(new List<BaseItem> { item }, CancellationToken.None);
                }

                if (item is Series)
                {
                    HiddenSeriesIndex.Set(user.InternalId, item.InternalId, false);
                }

                return scoped
                    ? "已取消保留。现在还有没看完的内容，所以继续显示。"
                    : "已取消保留。这部不在该用户选择的媒体库里，所以继续显示。";
            }

            AddBlockedTag(user, TagNames.ForUser(user.Id));
            if (TrySetTag(item, TagNames.ForUser(user.Id), true, out var tagged) && tagged)
            {
                UpdateChanged(new List<BaseItem> { item }, CancellationToken.None);
            }

            if (item is Series)
            {
                HiddenSeriesIndex.Set(user.InternalId, item.InternalId, true);
            }

            _logger.Info("已重新隐藏 {0}。", item.Name);
            return "已重新隐藏。";
        }

        private ListedItems ListRowsCore()
        {
            var rows = new List<ListedItem>();
            var keeps = new List<ItemKeep>(ReadKeeps());
            var keepsChanged = false;
            var listed = new HashSet<string>();
            foreach (var scope in EnabledScopes())
            {
                var user = _users.GetUserById(scope.UserId);
                var userName = user == null || string.IsNullOrEmpty(user.Name)
                    ? scope.UserId.ToString("D")
                    : user.Name;
                var tag = TagNames.ForUser(scope.UserId);
                foreach (var item in FindTagged(tag, CancellationToken.None))
                {
                    if (!(item is Movie) && !(item is Series))
                    {
                        continue;
                    }

                    if (!listed.Add(PairKey(scope.UserId, item.Id)))
                    {
                        continue;
                    }

                    rows.Add(Describe(scope.UserId, userName, item, hidden: true));
                }

                for (var index = keeps.Count - 1; index >= 0; index--)
                {
                    var keep = keeps[index];
                    if (keep.UserId != scope.UserId)
                    {
                        continue;
                    }

                    var item = _library.GetItemById(keep.ItemId);
                    if (!(item is Movie) && !(item is Series))
                    {
                        keeps.RemoveAt(index);
                        keepsChanged = true;
                        continue;
                    }

                    if (!listed.Add(PairKey(scope.UserId, item.Id)))
                    {
                        continue;
                    }

                    rows.Add(Describe(scope.UserId, userName, item, hidden: false));
                }
            }

            for (var index = keeps.Count - 1; index >= 0; index--)
            {
                var keep = keeps[index];
                if (listed.Contains(PairKey(keep.UserId, keep.ItemId)))
                {
                    continue;
                }

                var item = _library.GetItemById(keep.ItemId);
                if (item is Movie || item is Series)
                {
                    continue;
                }

                keeps.RemoveAt(index);
                keepsChanged = true;
            }

            if (keepsChanged)
            {
                StoreKeeps(keeps);
            }

            rows.Sort(CompareRows);
            var total = rows.Count;
            if (rows.Count > ListCap)
            {
                rows.RemoveRange(ListCap, rows.Count - ListCap);
            }

            return new ListedItems
            {
                Rows = rows.ToArray(),
                Total = total
            };
        }

        private void RebuildIndex()
        {
            if (!Configuration.Enabled)
            {
                return;
            }

            foreach (var scope in EnabledScopes())
            {
                var user = _users.GetUserById(scope.UserId);
                if (user == null)
                {
                    continue;
                }

                var seriesIds = new List<long>();
                foreach (var item in FindTagged(TagNames.ForUser(scope.UserId), CancellationToken.None))
                {
                    if (item is Series)
                    {
                        seriesIds.Add(item.InternalId);
                    }
                }

                HiddenSeriesIndex.Replace(user.InternalId, seriesIds);
            }
        }

        private IEnumerable<UserLibraryScope> EnabledScopes()
        {
            var users = Configuration.Users ?? Array.Empty<UserLibraryScope>();
            var last = new Dictionary<Guid, UserLibraryScope>();
            foreach (var user in users)
            {
                if (user.UserId != Guid.Empty)
                {
                    last[user.UserId] = user;
                }
            }

            return last.Values;
        }

        private WatchDecision Judge(
            User user,
            BaseItem item,
            IReadOnlyCollection<ItemKeep> keeps,
            bool inScope,
            CancellationToken cancellationToken)
        {
            if (!inScope)
            {
                return new WatchDecision(false, false);
            }

            var hasKeep = KeepRecords.Contains(keeps, user.Id, item.Id);
            if (item is Movie movie)
            {
                return WatchRules.DecideMovie(IsMainMovie(movie), Played(user, movie), hasKeep);
            }

            if (item is Series series)
            {
                return WatchRules.DecideSeries(EpisodeFacts(user, series, cancellationToken), hasKeep);
            }

            return new WatchDecision(false, false);
        }

        private List<EpisodeFact> EpisodeFacts(User user, Series series, CancellationToken cancellationToken)
        {
            var episodes = EpisodesOf(series, cancellationToken);
            var facts = new List<EpisodeFact>(episodes.Length);
            foreach (var item in episodes)
            {
                if (!(item is Episode episode))
                {
                    continue;
                }

                facts.Add(new EpisodeFact(
                    episode.Id.ToString("N"),
                    episode.ParentIndexNumber,
                    episode.IndexNumber,
                    Played(user, episode),
                    WatchRules.IsMainEpisode(
                        episode.LocationType == LocationType.Virtual,
                        episode.IsVirtualItem,
                        episode.IsMissingEpisode,
                        episode.ExtraType.HasValue,
                        !string.IsNullOrWhiteSpace(episode.Path))));
            }

            return facts;
        }

        private BaseItem[] EpisodesOf(Series series, CancellationToken cancellationToken)
        {
            var bySeries = Query(new InternalItemsQuery
            {
                Recursive = true,
                SeriesIds = new[] { series.InternalId },
                IncludeItemTypes = new[] { "Episode" }
            }, cancellationToken);
            var byParent = Query(new InternalItemsQuery
            {
                Parent = series,
                Recursive = true,
                IncludeItemTypes = new[] { "Episode" }
            }, cancellationToken);
            if (bySeries.Length == 0)
            {
                return byParent;
            }

            if (byParent.Length == 0)
            {
                return bySeries;
            }

            var map = new Dictionary<long, BaseItem>();
            foreach (var item in bySeries)
            {
                map[item.InternalId] = item;
            }

            foreach (var item in byParent)
            {
                map[item.InternalId] = item;
            }

            var all = new BaseItem[map.Count];
            map.Values.CopyTo(all, 0);
            return all;
        }

        private Dictionary<long, BaseItem> ItemsInLibraries(Guid[] libraryIds, CancellationToken cancellationToken)
        {
            var map = new Dictionary<long, BaseItem>();
            if (libraryIds == null)
            {
                return map;
            }

            foreach (var libraryId in libraryIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (libraryId == Guid.Empty)
                {
                    continue;
                }

                var folder = _library.GetItemById(libraryId);
                if (folder == null)
                {
                    _logger.Warn("找不到媒体库 {0}。", libraryId);
                    continue;
                }

                var items = Query(new InternalItemsQuery
                {
                    Parent = folder,
                    Recursive = true,
                    IncludeItemTypes = new[] { "Movie", "Series" }
                }, cancellationToken);
                foreach (var item in items)
                {
                    if (item is Movie || item is Series)
                    {
                        map[item.InternalId] = item;
                    }
                }
            }

            return map;
        }

        private List<BaseItem> FindTagged(string tag, CancellationToken cancellationToken)
        {
            var map = new Dictionary<long, BaseItem>();
            TakeTagged(_library.RootFolder, tag, map, cancellationToken);
            var folders = _library.GetVirtualFolders();
            if (folders != null)
            {
                foreach (var folder in folders)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    TakeTagged(_library.GetItemById(ResolveLibraryId(folder)), tag, map, cancellationToken);
                }
            }

            return new List<BaseItem>(map.Values);
        }

        private void TakeTagged(BaseItem parent, string tag, Dictionary<long, BaseItem> map, CancellationToken cancellationToken)
        {
            if (parent == null)
            {
                return;
            }

            var items = Query(new InternalItemsQuery
            {
                Parent = parent,
                Recursive = true,
                Tags = new[] { tag },
                IncludeItemTypes = new[] { "Movie", "Series" }
            }, cancellationToken);
            foreach (var item in items)
            {
                if ((item is Movie || item is Series) && TagEdits.Contains(item.Tags, tag))
                {
                    map[item.InternalId] = item;
                }
            }
        }

        private int StripOwnedTags(string tagOrNull, CancellationToken cancellationToken)
        {
            var changed = new List<BaseItem>();
            var seen = new HashSet<long>();
            foreach (var item in MoviesAndSeries(cancellationToken))
            {
                if (!seen.Add(item.InternalId))
                {
                    continue;
                }

                var next = tagOrNull == null ? WithoutOwnedTags(item.Tags) : TagEdits.Remove(item.Tags, tagOrNull);
                if (SameTags(item.Tags, next))
                {
                    continue;
                }

                item.Tags = next;
                changed.Add(item);
            }

            UpdateChanged(changed, cancellationToken);
            return changed.Count;
        }

        private IEnumerable<BaseItem> MoviesAndSeries(CancellationToken cancellationToken)
        {
            var seen = new HashSet<long>();
            var parents = new List<BaseItem>();
            if (_library.RootFolder != null)
            {
                parents.Add(_library.RootFolder);
            }

            var folders = _library.GetVirtualFolders();
            if (folders != null)
            {
                foreach (var folder in folders)
                {
                    var item = _library.GetItemById(ResolveLibraryId(folder));
                    if (item != null)
                    {
                        parents.Add(item);
                    }
                }
            }

            foreach (var parent in parents)
            {
                var items = Query(new InternalItemsQuery
                {
                    Parent = parent,
                    Recursive = true,
                    IncludeItemTypes = new[] { "Movie", "Series" }
                }, cancellationToken);
                foreach (var item in items)
                {
                    if ((item is Movie || item is Series) && seen.Add(item.InternalId))
                    {
                        yield return item;
                    }
                }
            }
        }

        private void UpdateChanged(List<BaseItem> changed, CancellationToken cancellationToken)
        {
            for (var offset = 0; offset < changed.Count; offset += UpdateChunk)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(UpdateChunk, changed.Count - offset);
                var batch = changed.GetRange(offset, count);
                _library.UpdateItems(batch, null, ItemUpdateType.MetadataEdit, (MetadataRefreshOptions)null, cancellationToken);
            }
        }

        private void AddBlockedTag(User user, string tag)
        {
            var policy = _users.GetUserPolicy(user);
            if (policy == null || policy.IsTagBlockingModeInclusive || TagEdits.Contains(policy.BlockedTags, tag))
            {
                return;
            }

            policy.BlockedTags = TagEdits.Add(policy.BlockedTags, tag);
            _users.UpdateUserPolicy(user.InternalId, policy);
        }

        private void RemoveBlockedTag(User user, string tag)
        {
            var policy = _users.GetUserPolicy(user);
            if (policy == null || !TagEdits.Contains(policy.BlockedTags, tag))
            {
                return;
            }

            policy.BlockedTags = TagEdits.Remove(policy.BlockedTags, tag);
            _users.UpdateUserPolicy(user.InternalId, policy);
        }

        private void RemoveOwnedBlockedTags(User user)
        {
            var policy = _users.GetUserPolicy(user);
            if (policy?.BlockedTags == null)
            {
                return;
            }

            var kept = new List<string>();
            var changed = false;
            foreach (var tag in policy.BlockedTags)
            {
                if (string.IsNullOrEmpty(tag))
                {
                    continue;
                }

                if (TagNames.IsOurs(tag))
                {
                    changed = true;
                    continue;
                }

                kept.Add(tag);
            }

            if (!changed)
            {
                return;
            }

            policy.BlockedTags = kept.ToArray();
            _users.UpdateUserPolicy(user.InternalId, policy);
        }

        private User[] AllUsers()
        {
            var users = _users.GetUserList(new UserQuery());
            return users ?? Array.Empty<User>();
        }

        private BaseItem[] Query(InternalItemsQuery query, CancellationToken cancellationToken)
        {
            var items = _library.GetItemList(query, cancellationToken);
            return items ?? Array.Empty<BaseItem>();
        }

        private bool Played(User user, BaseItem item)
        {
            return _userData.GetUserData(user, item)?.Played == true;
        }

        private static bool IsMainMovie(BaseItem item)
        {
            return WatchRules.IsMainMovie(
                item.LocationType == LocationType.Virtual,
                item.IsVirtualItem,
                !string.IsNullOrWhiteSpace(item.Path));
        }

        private static bool InScope(BaseItem item, Guid[] libraryIds)
        {
            if (item?.CollectionFolders == null || libraryIds == null || libraryIds.Length == 0)
            {
                return false;
            }

            foreach (var folder in item.CollectionFolders)
            {
                if (folder == null)
                {
                    continue;
                }

                foreach (var libraryId in libraryIds)
                {
                    if (folder.Id == libraryId)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static bool TrySetTag(BaseItem item, string tag, bool hide, List<BaseItem> changed)
        {
            if (!TrySetTag(item, tag, hide, out var updated) || !updated)
            {
                return false;
            }

            changed.Add(item);
            return true;
        }

        private static bool TrySetTag(BaseItem item, string tag, bool hide, out bool changed)
        {
            var next = hide ? TagEdits.Add(item.Tags, tag) : TagEdits.Remove(item.Tags, tag);
            changed = !SameTags(item.Tags, next);
            if (!changed)
            {
                return false;
            }

            item.Tags = next;
            return true;
        }

        private static bool DropKeep(List<ItemKeep> keeps, Guid userId, Guid itemId)
        {
            var removed = false;
            for (var index = keeps.Count - 1; index >= 0; index--)
            {
                if (keeps[index].UserId == userId && keeps[index].ItemId == itemId)
                {
                    keeps.RemoveAt(index);
                    removed = true;
                }
            }

            return removed;
        }

        private ItemKeep[] ReadKeeps()
        {
            var source = Configuration.Keeps ?? Array.Empty<KeepVisibleRecord>();
            var keeps = new ItemKeep[source.Length];
            for (var index = 0; index < source.Length; index++)
            {
                keeps[index] = new ItemKeep(source[index].UserId, source[index].ItemId);
            }

            return keeps;
        }

        private void StoreKeeps(IReadOnlyList<ItemKeep> keeps)
        {
            var next = new KeepVisibleRecord[keeps.Count];
            for (var index = 0; index < keeps.Count; index++)
            {
                next[index] = new KeepVisibleRecord
                {
                    UserId = keeps[index].UserId,
                    ItemId = keeps[index].ItemId
                };
            }

            Configuration.Keeps = next;
            Plugin.Instance.SaveConfiguration();
        }

        private Guid ResolveLibraryId(VirtualFolderInfo folder)
        {
            if (folder == null)
            {
                return Guid.Empty;
            }

            Guid.TryParse(folder.ItemId, out var itemId);
            Guid.TryParse(folder.Id, out var id);
            Guid.TryParse(folder.Guid, out var guid);
            BaseItem item = null;
            if (itemId != Guid.Empty)
            {
                item = _library.GetItemById(itemId);
            }

            if (item == null && id != Guid.Empty)
            {
                item = _library.GetItemById(id);
            }

            if (item == null && guid != Guid.Empty)
            {
                item = _library.GetItemById(guid);
            }

            if (itemId != Guid.Empty && id != Guid.Empty && itemId != id)
            {
                _logger.Info("媒体库 {0} 的 ItemId 和 Id 不一致，使用库项目 {1}。", folder.Name, item?.Id ?? itemId);
            }

            if (item != null)
            {
                return item.Id;
            }

            if (itemId != Guid.Empty)
            {
                return itemId;
            }

            if (id != Guid.Empty)
            {
                return id;
            }

            if (guid != Guid.Empty)
            {
                return guid;
            }

            _logger.Warn("媒体库 {0} 没有可用的 Id。", folder.Name);
            return Guid.Empty;
        }

        private static string LibraryLabel(VirtualFolderInfo folder)
        {
            var kind = CollectionKind(folder.CollectionType);
            if (string.IsNullOrEmpty(folder.Name))
            {
                return kind;
            }

            return string.IsNullOrEmpty(kind) ? folder.Name : folder.Name + "（" + kind + "）";
        }

        private static string CollectionKind(string collectionType)
        {
            switch (collectionType)
            {
                case "movies":
                    return "电影";
                case "tvshows":
                    return "剧集";
                case "homevideos":
                    return "家庭视频";
                case "music":
                    return "音乐";
                case "boxsets":
                    return "合集";
                case "playlists":
                    return "播放列表";
                case "folders":
                    return "文件夹";
                case "musicvideos":
                    return "音乐视频";
                case "books":
                    return "图书";
                case "photos":
                    return "照片";
                case "livetv":
                    return "直播";
                case "audiobooks":
                    return "有声书";
                default:
                    return string.IsNullOrEmpty(collectionType) ? "混合" : collectionType;
            }
        }

        private static ListedItem Describe(Guid userId, string userName, BaseItem item, bool hidden)
        {
            var library = string.Empty;
            if (item.CollectionFolders != null && item.CollectionFolders.Length > 0 && item.CollectionFolders[0] != null)
            {
                library = item.CollectionFolders[0].Name ?? string.Empty;
            }

            return new ListedItem
            {
                UserId = userId,
                UserName = userName,
                ItemId = item.Id,
                Name = string.IsNullOrEmpty(item.Name) ? item.Id.ToString("D") : item.Name,
                Kind = item is Series ? "剧" : "电影",
                Year = item.ProductionYear,
                Library = library,
                Hidden = hidden
            };
        }

        private static int CompareRows(ListedItem left, ListedItem right)
        {
            var name = string.Compare(left.UserName, right.UserName, StringComparison.Ordinal);
            if (name != 0)
            {
                return name;
            }

            if (left.Hidden != right.Hidden)
            {
                return left.Hidden ? -1 : 1;
            }

            return string.Compare(left.Name, right.Name, StringComparison.Ordinal);
        }

        private static string PairKey(Guid userId, Guid itemId)
        {
            return userId.ToString("N") + ":" + itemId.ToString("N");
        }

        private static bool SameTags(string[] current, string[] next)
        {
            var left = current ?? Array.Empty<string>();
            var right = next ?? Array.Empty<string>();
            if (left.Length != right.Length)
            {
                return false;
            }

            for (var index = 0; index < left.Length; index++)
            {
                if (!string.Equals(left[index], right[index], StringComparison.Ordinal))
                {
                    return false;
                }
            }

            return true;
        }

        private static string[] WithoutOwnedTags(IEnumerable<string> tags)
        {
            var list = new List<string>();
            if (tags == null)
            {
                return list.ToArray();
            }

            foreach (var tag in tags)
            {
                if (!string.IsNullOrEmpty(tag) && !TagNames.IsOurs(tag))
                {
                    list.Add(tag);
                }
            }

            return list.ToArray();
        }
    }

    internal sealed class UserAccount
    {
        public Guid Id { get; set; }

        public string Name { get; set; }
    }
}
