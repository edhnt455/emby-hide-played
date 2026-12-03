using System;
using System.Collections.Generic;

namespace HidePlayed.Rules
{
    public readonly struct UserScopeDraft
    {
        public UserScopeDraft(bool enabled, Guid[]? libraryIds)
        {
            Enabled = enabled;
            LibraryIds = libraryIds ?? Array.Empty<Guid>();
        }

        public bool Enabled { get; }
        public Guid[] LibraryIds { get; }
    }

    public sealed class UserScopeDraftSet
    {
        private readonly Dictionary<Guid, UserScopeDraft> _drafts = new Dictionary<Guid, UserScopeDraft>();

        public UserScopeDraftSet(IReadOnlyCollection<UserLibraries>? savedScopes)
        {
            if (savedScopes == null)
            {
                return;
            }

            foreach (var scope in savedScopes)
            {
                if (scope == null || scope.UserId == Guid.Empty)
                {
                    continue;
                }

                _drafts[scope.UserId] = new UserScopeDraft(true, SettingsScopeHelpers.CleanIds(scope.LibraryIds));
            }
        }

        public UserScopeDraft Get(Guid userId)
        {
            return userId != Guid.Empty && _drafts.TryGetValue(userId, out var draft)
                ? draft
                : new UserScopeDraft(false, Array.Empty<Guid>());
        }

        public void Set(Guid userId, bool enabled, IEnumerable<Guid>? libraryIds)
        {
            if (userId == Guid.Empty)
            {
                return;
            }

            _drafts[userId] = new UserScopeDraft(enabled, SettingsScopeHelpers.CleanIds(libraryIds));
        }

        public Guid DefaultUserId(IReadOnlyList<Guid>? accountIds)
        {
            if (accountIds == null || accountIds.Count == 0)
            {
                return Guid.Empty;
            }

            foreach (var accountId in accountIds)
            {
                if (accountId != Guid.Empty && Get(accountId).Enabled)
                {
                    return accountId;
                }
            }

            foreach (var accountId in accountIds)
            {
                if (accountId != Guid.Empty)
                {
                    return accountId;
                }
            }

            return Guid.Empty;
        }

        public bool TryBuildScopes(
            IReadOnlyList<Guid>? accountIds,
            bool hadPreviousScopes,
            out UserLibraries[] scopes,
            out string errorMessage)
        {
            if (accountIds == null || accountIds.Count == 0)
            {
                if (hadPreviousScopes)
                {
                    scopes = Array.Empty<UserLibraries>();
                    errorMessage = "这次没有读到用户 Id，设置没有保存。";
                    return false;
                }

                scopes = Array.Empty<UserLibraries>();
                errorMessage = string.Empty;
                return true;
            }

            var parsed = new List<UserLibraries>();
            var seen = new HashSet<Guid>();
            var anyId = false;
            foreach (var accountId in accountIds)
            {
                if (accountId == Guid.Empty || !seen.Add(accountId))
                {
                    continue;
                }

                anyId = true;
                var draft = Get(accountId);
                if (!draft.Enabled)
                {
                    continue;
                }

                parsed.Add(new UserLibraries(accountId, draft.LibraryIds));
            }

            if (!anyId)
            {
                scopes = Array.Empty<UserLibraries>();
                errorMessage = "这次没有读到用户 Id，设置没有保存。";
                return false;
            }

            scopes = parsed.ToArray();
            errorMessage = string.Empty;
            return true;
        }
    }

    public static class SettingsScopeHelpers
    {
        public static Guid[] CleanIds(IEnumerable<Guid>? ids)
        {
            if (ids == null)
            {
                return Array.Empty<Guid>();
            }

            var cleaned = new List<Guid>();
            var seen = new HashSet<Guid>();
            foreach (var id in ids)
            {
                if (id != Guid.Empty && seen.Add(id))
                {
                    cleaned.Add(id);
                }
            }

            return cleaned.ToArray();
        }

        public static Guid[] FilterIds(IEnumerable<Guid>? selectedIds, IEnumerable<Guid>? allowedIds)
        {
            if (selectedIds == null || allowedIds == null)
            {
                return Array.Empty<Guid>();
            }

            var allowed = new HashSet<Guid>();
            foreach (var id in allowedIds)
            {
                if (id != Guid.Empty)
                {
                    allowed.Add(id);
                }
            }

            if (allowed.Count == 0)
            {
                return Array.Empty<Guid>();
            }

            var filtered = new List<Guid>();
            var seen = new HashSet<Guid>();
            foreach (var id in selectedIds)
            {
                if (id != Guid.Empty && allowed.Contains(id) && seen.Add(id))
                {
                    filtered.Add(id);
                }
            }

            return filtered.ToArray();
        }

        public static string JoinIds(IEnumerable<Guid>? ids)
        {
            var cleaned = CleanIds(ids);
            if (cleaned.Length == 0)
            {
                return string.Empty;
            }

            var parts = new string[cleaned.Length];
            for (var index = 0; index < cleaned.Length; index++)
            {
                parts[index] = cleaned[index].ToString("D");
            }

            return string.Join(",", parts);
        }

        public static Guid[] ParseIds(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return Array.Empty<Guid>();
            }

            var ids = new List<Guid>();
            var seen = new HashSet<Guid>();
            var parts = text.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                if (!Guid.TryParse(part.Trim(), out var id) || id == Guid.Empty || !seen.Add(id))
                {
                    continue;
                }

                ids.Add(id);
            }

            return ids.ToArray();
        }

        public static string FormatUserOptionLabel(string? userName, Guid userId, bool enabled, int libraryCount)
        {
            var baseName = string.IsNullOrEmpty(userName) ? userId.ToString("D") : userName;
            if (!enabled)
            {
                return baseName;
            }

            return libraryCount > 0
                ? baseName + "（已启用，" + libraryCount + " 个库）"
                : baseName + "（已启用，未选库）";
        }
    }
}
