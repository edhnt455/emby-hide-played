using System.Collections.Concurrent;
using System.Collections.Generic;
using HidePlayed.Rules;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;

namespace HidePlayed.Patches
{
    internal static class HiddenSeriesIndex
    {
        private static readonly ConcurrentDictionary<long, ConcurrentDictionary<long, byte>> ByUser =
            new ConcurrentDictionary<long, ConcurrentDictionary<long, byte>>();

        public static bool Contains(long userInternalId, long seriesInternalId)
        {
            return ByUser.TryGetValue(userInternalId, out var seriesIds)
                && seriesIds.ContainsKey(seriesInternalId);
        }

        public static void Set(long userInternalId, long seriesInternalId, bool hidden)
        {
            var seriesIds = ByUser.GetOrAdd(userInternalId, _ => new ConcurrentDictionary<long, byte>());
            if (hidden)
            {
                seriesIds[seriesInternalId] = 0;
            }
            else
            {
                seriesIds.TryRemove(seriesInternalId, out _);
            }
        }

        public static void Replace(long userInternalId, IEnumerable<long> seriesInternalIds)
        {
            var seriesIds = new ConcurrentDictionary<long, byte>();
            foreach (var seriesInternalId in seriesInternalIds)
            {
                seriesIds[seriesInternalId] = 0;
            }

            ByUser[userInternalId] = seriesIds;
        }

        public static void Clear(long userInternalId)
        {
            ByUser.TryRemove(userInternalId, out _);
        }

        public static void RemoveSeries(long seriesInternalId)
        {
            foreach (var entry in ByUser)
            {
                entry.Value.TryRemove(seriesInternalId, out _);
            }
        }
    }

    internal static class WriteGuard
    {
        [System.ThreadStatic]
        private static int _depth;

        public static bool IsWriting => _depth > 0;

        public static void Run(System.Action action)
        {
            _depth++;
            try
            {
                action();
            }
            finally
            {
                _depth--;
            }
        }

        public static T Run<T>(System.Func<T> action)
        {
            _depth++;
            try
            {
                return action();
            }
            finally
            {
                _depth--;
            }
        }
    }

    internal static class VisibilityPatch
    {
        public static void HideChildrenOfHiddenSeries(BaseItem __instance, User user, ref bool __result)
        {
            if (!__result || user == null || __instance == null)
            {
                return;
            }

            if (!(__instance is Episode) && !(__instance is Season))
            {
                return;
            }

            if (__instance.SeriesId > 0 && HiddenSeriesIndex.Contains(user.InternalId, __instance.SeriesId))
            {
                __result = false;
            }
        }
    }

    internal static class NfoTagPatch
    {
        public static void StripSavedTags(List<string> __result)
        {
            __result?.RemoveAll(tag => TagNames.IsOurs(tag));
        }
    }
}
