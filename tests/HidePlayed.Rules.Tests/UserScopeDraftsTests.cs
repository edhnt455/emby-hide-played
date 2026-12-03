using System;
using HidePlayed.Rules;
using Xunit;

namespace HidePlayed.Rules.Tests
{
    public class UserScopeDraftsTests
    {
        private static readonly Guid UserA = Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly Guid UserB = Guid.Parse("22222222-2222-2222-2222-222222222222");
        private static readonly Guid UserC = Guid.Parse("33333333-3333-3333-3333-333333333333");
        private static readonly Guid Lib1 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1");
        private static readonly Guid Lib2 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2");
        private static readonly Guid Lib3 = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa3");

        [Fact]
        public void Default_user_prefers_first_enabled_account_and_falls_back_to_first_account()
        {
            var withEnabled = new UserScopeDraftSet(new[]
            {
                new UserLibraries(UserB, new[] { Lib1 })
            });
            Assert.Equal(UserB, withEnabled.DefaultUserId(new[] { UserA, UserB, UserC }));

            var noneEnabled = new UserScopeDraftSet(Array.Empty<UserLibraries>());
            Assert.Equal(UserA, noneEnabled.DefaultUserId(new[] { UserA, UserB }));
            Assert.Equal(Guid.Empty, noneEnabled.DefaultUserId(Array.Empty<Guid>()));
        }

        [Fact]
        public void Editing_one_user_preserves_untouched_enabled_users_and_multiple_switches()
        {
            var drafts = new UserScopeDraftSet(new[]
            {
                new UserLibraries(UserB, new[] { Lib1, Lib2 })
            });

            // Simulate editing UserA, switching to UserC, editing UserC, and saving
            drafts.Set(UserA, enabled: true, new[] { Lib2 });
            drafts.Set(UserC, enabled: true, Array.Empty<Guid>());

            Assert.True(drafts.TryBuildScopes(new[] { UserA, UserB, UserC }, hadPreviousScopes: true, out var scopes, out var error));
            Assert.Equal(string.Empty, error);
            Assert.Equal(3, scopes.Length);
            Assert.Equal(UserA, scopes[0].UserId);
            Assert.Equal(new[] { Lib2 }, scopes[0].LibraryIds);
            Assert.Equal(UserB, scopes[1].UserId);
            Assert.Equal(new[] { Lib1, Lib2 }, scopes[1].LibraryIds);
            Assert.Equal(UserC, scopes[2].UserId);
            Assert.Empty(scopes[2].LibraryIds);
        }

        [Fact]
        public void Disabling_a_user_excludes_them_from_built_scopes()
        {
            var drafts = new UserScopeDraftSet(new[]
            {
                new UserLibraries(UserA, new[] { Lib1 }),
                new UserLibraries(UserB, new[] { Lib2 })
            });

            drafts.Set(UserA, enabled: false, new[] { Lib1 });

            Assert.True(drafts.TryBuildScopes(new[] { UserA, UserB }, hadPreviousScopes: true, out var scopes, out _));
            Assert.Single(scopes);
            Assert.Equal(UserB, scopes[0].UserId);
            Assert.Equal(new[] { Lib2 }, scopes[0].LibraryIds);
        }

        [Fact]
        public void Empty_accounts_refuses_to_overwrite_existing_saved_scopes()
        {
            var drafts = new UserScopeDraftSet(new[]
            {
                new UserLibraries(UserA, new[] { Lib1 })
            });

            Assert.False(drafts.TryBuildScopes(Array.Empty<Guid>(), hadPreviousScopes: true, out var scopes, out var error));
            Assert.Empty(scopes);
            Assert.False(string.IsNullOrEmpty(error));

            Assert.True(drafts.TryBuildScopes(Array.Empty<Guid>(), hadPreviousScopes: false, out scopes, out error));
            Assert.Empty(scopes);
            Assert.Equal(string.Empty, error);
        }

        [Fact]
        public void Library_id_helpers_deduplicate_filter_and_roundtrip()
        {
            var parsed = SettingsScopeHelpers.ParseIds($" {Lib1:D} ; {Lib2:N} , {Lib1:D} , bad-guid ");
            Assert.Equal(new[] { Lib1, Lib2 }, parsed);

            var filtered = SettingsScopeHelpers.FilterIds(new[] { Lib1, Lib2, Lib3 }, new[] { Lib2, Lib3 });
            Assert.Equal(new[] { Lib2, Lib3 }, filtered);

            var joined = SettingsScopeHelpers.JoinIds(filtered);
            Assert.Equal($"{Lib2:D},{Lib3:D}", joined);
        }

        [Fact]
        public void User_option_label_reflects_enabled_state_and_library_count()
        {
            Assert.Equal("alice", SettingsScopeHelpers.FormatUserOptionLabel("alice", UserA, enabled: false, libraryCount: 2));
            Assert.Equal("alice（已启用，2 个库）", SettingsScopeHelpers.FormatUserOptionLabel("alice", UserA, enabled: true, libraryCount: 2));
            Assert.Equal("alice（已启用，未选库）", SettingsScopeHelpers.FormatUserOptionLabel("alice", UserA, enabled: true, libraryCount: 0));
        }
    }
}
