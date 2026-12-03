using System;
using System.Collections.Generic;

namespace HidePlayed.Rules
{
    public sealed class UserLibraries
    {
        public UserLibraries(Guid userId, IReadOnlyCollection<Guid>? libraryIds)
        {
            UserId = userId;
            var ids = new List<Guid>();
            if (libraryIds != null)
            {
                foreach (var libraryId in libraryIds)
                {
                    if (libraryId != Guid.Empty && !ids.Contains(libraryId))
                    {
                        ids.Add(libraryId);
                    }
                }
            }

            LibraryIds = ids.ToArray();
        }

        public Guid UserId { get; }
        public Guid[] LibraryIds { get; }
    }

    public sealed class SettingsSnapshot
    {
        public SettingsSnapshot(bool enabled, IReadOnlyCollection<UserLibraries>? users)
        {
            Enabled = enabled;
            var map = new Dictionary<Guid, Guid[]>();
            if (users != null)
            {
                foreach (var user in users)
                {
                    if (user.UserId == Guid.Empty)
                    {
                        continue;
                    }

                    map[user.UserId] = user.LibraryIds;
                }
            }

            Users = map;
        }

        public bool Enabled { get; }
        public IReadOnlyDictionary<Guid, Guid[]> Users { get; }
    }

    public sealed class SettingsPlan
    {
        public SettingsPlan(IReadOnlyList<Guid> clearUsers, IReadOnlyList<Guid> reconcileUsers)
        {
            ClearUsers = clearUsers;
            ReconcileUsers = reconcileUsers;
        }

        public IReadOnlyList<Guid> ClearUsers { get; }
        public IReadOnlyList<Guid> ReconcileUsers { get; }

        public static SettingsPlan Between(SettingsSnapshot before, SettingsSnapshot after)
        {
            if (!after.Enabled)
            {
                if (!before.Enabled)
                {
                    return new SettingsPlan(Array.Empty<Guid>(), Array.Empty<Guid>());
                }

                return new SettingsPlan(Ids(before.Users.Keys), Array.Empty<Guid>());
            }

            if (!before.Enabled)
            {
                return new SettingsPlan(Array.Empty<Guid>(), Ids(after.Users.Keys));
            }

            var clear = new List<Guid>();
            var reconcile = new List<Guid>();
            foreach (var userId in before.Users.Keys)
            {
                if (!after.Users.ContainsKey(userId))
                {
                    clear.Add(userId);
                }
            }

            foreach (var pair in after.Users)
            {
                if (!before.Users.TryGetValue(pair.Key, out var previous) || !SameSet(previous, pair.Value))
                {
                    reconcile.Add(pair.Key);
                }
            }

            return new SettingsPlan(clear, reconcile);
        }

        private static Guid[] Ids(IEnumerable<Guid> ids)
        {
            var list = new List<Guid>();
            foreach (var id in ids)
            {
                list.Add(id);
            }

            return list.ToArray();
        }

        private static bool SameSet(Guid[] left, Guid[] right)
        {
            if (left.Length != right.Length)
            {
                return false;
            }

            foreach (var id in left)
            {
                var found = false;
                foreach (var candidate in right)
                {
                    if (candidate == id)
                    {
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public static class KeepRecords
    {
        public static bool Contains(IEnumerable<ItemKeep>? keeps, Guid userId, Guid itemId)
        {
            if (keeps == null)
            {
                return false;
            }

            foreach (var keep in keeps)
            {
                if (keep.UserId == userId && keep.ItemId == itemId)
                {
                    return true;
                }
            }

            return false;
        }

        public static ItemKeep[] Add(IEnumerable<ItemKeep>? keeps, Guid userId, Guid itemId)
        {
            var list = Copy(keeps);
            if (!Contains(list, userId, itemId))
            {
                list.Add(new ItemKeep(userId, itemId));
            }

            return list.ToArray();
        }

        public static ItemKeep[] Remove(IEnumerable<ItemKeep>? keeps, Guid userId, Guid itemId)
        {
            var list = new List<ItemKeep>();
            if (keeps != null)
            {
                foreach (var keep in keeps)
                {
                    if (keep.UserId != userId || keep.ItemId != itemId)
                    {
                        list.Add(keep);
                    }
                }
            }

            return list.ToArray();
        }

        public static ItemKeep[] RemoveUser(IEnumerable<ItemKeep>? keeps, Guid userId)
        {
            var list = new List<ItemKeep>();
            if (keeps != null)
            {
                foreach (var keep in keeps)
                {
                    if (keep.UserId != userId)
                    {
                        list.Add(keep);
                    }
                }
            }

            return list.ToArray();
        }

        public static ItemKeep[] RemoveItem(IEnumerable<ItemKeep>? keeps, Guid itemId)
        {
            var list = new List<ItemKeep>();
            if (keeps != null)
            {
                foreach (var keep in keeps)
                {
                    if (keep.ItemId != itemId)
                    {
                        list.Add(keep);
                    }
                }
            }

            return list.ToArray();
        }

        private static List<ItemKeep> Copy(IEnumerable<ItemKeep>? keeps)
        {
            var list = new List<ItemKeep>();
            if (keeps != null)
            {
                list.AddRange(keeps);
            }

            return list;
        }
    }

    public readonly struct ItemKeep
    {
        public ItemKeep(Guid userId, Guid itemId)
        {
            UserId = userId;
            ItemId = itemId;
        }

        public Guid UserId { get; }
        public Guid ItemId { get; }
    }
}
