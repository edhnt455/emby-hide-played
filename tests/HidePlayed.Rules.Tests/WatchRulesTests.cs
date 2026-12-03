using System.Collections.Generic;
using HidePlayed.Rules;
using Xunit;

namespace HidePlayed.Rules.Tests
{
    public class WatchRulesTests
    {
        [Fact]
        public void Series_hides_when_every_main_episode_is_played()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Episode("a", 1, 1, played: true),
                Episode("b", 1, 2, played: true)
            }, hasKeep: false);

            Assert.True(decision.Hide);
            Assert.False(decision.DropKeep);
        }

        [Fact]
        public void Series_stays_visible_when_a_main_episode_is_unplayed_and_drops_keep()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Episode("a", 1, 1, played: true),
                Episode("b", 1, 2, played: false)
            }, hasKeep: true);

            Assert.False(decision.Hide);
            Assert.True(decision.DropKeep);
        }

        [Fact]
        public void Series_without_main_episodes_stays_visible_and_keeps_the_record()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Extra("sp", 0, 1, played: false),
                Missing("missing", 1, 3, played: false)
            }, hasKeep: true);

            Assert.False(decision.Hide);
            Assert.False(decision.DropKeep);
        }

        [Fact]
        public void Season_zero_regular_episode_counts_as_main()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Episode("ep", 1, 1, played: true),
                Episode("ova", 0, 1, played: false)
            }, hasKeep: false);

            Assert.False(decision.Hide);
            Assert.True(decision.DropKeep);
        }

        [Fact]
        public void Unplayed_extra_does_not_keep_a_finished_series_visible()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Episode("ep", 1, 1, played: true),
                Extra("ncop", 0, 1, played: false)
            }, hasKeep: false);

            Assert.True(decision.Hide);
        }

        [Fact]
        public void Versions_of_the_same_episode_count_as_one()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Episode("a", 1, 1, played: true),
                Episode("b", 1, 1, played: false)
            }, hasKeep: false);

            Assert.True(decision.Hide);
            Assert.False(decision.DropKeep);
        }

        [Fact]
        public void Episodes_without_numbers_are_separate()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Episode("a", null, null, played: true),
                Episode("b", null, 1, played: false)
            }, hasKeep: false);

            Assert.False(decision.Hide);
            Assert.True(decision.DropKeep);
        }

        [Fact]
        public void Keep_record_leaves_a_finished_series_visible()
        {
            var decision = WatchRules.DecideSeries(new[]
            {
                Episode("a", 1, 1, played: true)
            }, hasKeep: true);

            Assert.False(decision.Hide);
            Assert.False(decision.DropKeep);
        }

        [Fact]
        public void Played_movie_hides_until_a_keep_record_exists()
        {
            Assert.True(WatchRules.DecideMovie(true, played: true, hasKeep: false).Hide);
            var kept = WatchRules.DecideMovie(true, played: true, hasKeep: true);
            Assert.False(kept.Hide);
            Assert.False(kept.DropKeep);
        }

        [Fact]
        public void Unplayed_movie_stays_visible_and_drops_keep()
        {
            var decision = WatchRules.DecideMovie(true, played: false, hasKeep: true);
            Assert.False(decision.Hide);
            Assert.True(decision.DropKeep);
        }

        [Fact]
        public void Movie_without_a_file_is_not_hidden()
        {
            Assert.False(WatchRules.IsMainMovie(virtualLocation: true, virtualItem: false, hasFile: false));
            var decision = WatchRules.DecideMovie(false, played: true, hasKeep: true);
            Assert.False(decision.Hide);
            Assert.False(decision.DropKeep);
        }

        [Theory]
        [InlineData(true, false, false, false, true, false)]
        [InlineData(false, true, false, false, true, false)]
        [InlineData(false, false, true, false, true, false)]
        [InlineData(false, false, false, true, true, false)]
        [InlineData(false, false, false, false, false, false)]
        [InlineData(false, false, false, false, true, true)]
        public void Main_episode_requires_a_real_file_and_no_extra_type(
            bool virtualLocation,
            bool virtualItem,
            bool missing,
            bool extra,
            bool hasFile,
            bool expected)
        {
            Assert.Equal(expected, WatchRules.IsMainEpisode(virtualLocation, virtualItem, missing, extra, hasFile));
        }

        private static EpisodeFact Episode(string id, int? season, int? episode, bool played)
        {
            return new EpisodeFact(id, season, episode, played, true);
        }

        private static EpisodeFact Extra(string id, int? season, int? episode, bool played)
        {
            return new EpisodeFact(id, season, episode, played, false);
        }

        private static EpisodeFact Missing(string id, int? season, int? episode, bool played)
        {
            return new EpisodeFact(id, season, episode, played, false);
        }
    }

    public class TagTests
    {
        [Fact]
        public void Tag_name_uses_the_user_id_and_ignores_the_old_script_tag()
        {
            var userId = System.Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
            var tag = TagNames.ForUser(userId);

            Assert.Equal("hideplayed:aaaaaaaabbbbccccddddeeeeeeeeeeee", tag);
            Assert.True(TagNames.IsOurs(tag));
            Assert.False(TagNames.IsOurs("watched-用户"));
            Assert.False(TagNames.IsOurs("hideplayed:not-a-guid"));
        }

        [Fact]
        public void Tag_edits_only_touch_the_named_tag()
        {
            var ours = TagNames.ForUser(System.Guid.NewGuid());
            var other = "manual";
            var added = TagEdits.Add(new[] { other }, ours);
            var removed = TagEdits.Remove(added, ours);

            Assert.Contains(other, added);
            Assert.Contains(ours, added);
            Assert.Equal(new[] { other }, removed);
            Assert.Equal(added, TagEdits.Add(added, ours));
        }
    }

    public class SettingsPlanTests
    {
        private static readonly System.Guid UserA = System.Guid.Parse("11111111-1111-1111-1111-111111111111");
        private static readonly System.Guid UserB = System.Guid.Parse("22222222-2222-2222-2222-222222222222");
        private static readonly System.Guid Library1 = System.Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa1");
        private static readonly System.Guid Library2 = System.Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaa2");

        [Fact]
        public void Turning_the_master_switch_on_reconciles_selected_users()
        {
            var plan = SettingsPlan.Between(
                Snapshot(false, User(UserA, Library1)),
                Snapshot(true, User(UserA, Library1), User(UserB, Library2)));

            Assert.Empty(plan.ClearUsers);
            Assert.Equal(new[] { UserA, UserB }, plan.ReconcileUsers);
        }

        [Fact]
        public void Turning_the_master_switch_off_clears_previous_users_only()
        {
            var plan = SettingsPlan.Between(
                Snapshot(true, User(UserA, Library1)),
                Snapshot(false, User(UserB, Library2)));

            Assert.Equal(new[] { UserA }, plan.ClearUsers);
            Assert.Empty(plan.ReconcileUsers);
        }

        [Fact]
        public void Removing_a_user_clears_that_user_and_a_library_change_reconciles()
        {
            var plan = SettingsPlan.Between(
                Snapshot(true, User(UserA, Library1), User(UserB, Library1)),
                Snapshot(true, User(UserB, Library1, Library2)));

            Assert.Equal(new[] { UserA }, plan.ClearUsers);
            Assert.Equal(new[] { UserB }, plan.ReconcileUsers);
        }

        [Fact]
        public void Same_selection_does_nothing()
        {
            var plan = SettingsPlan.Between(
                Snapshot(true, User(UserA, Library2, Library1)),
                Snapshot(true, User(UserA, Library1, Library2)));

            Assert.Empty(plan.ClearUsers);
            Assert.Empty(plan.ReconcileUsers);
        }

        [Fact]
        public void Changes_while_the_master_switch_stays_off_do_not_touch_tags()
        {
            var plan = SettingsPlan.Between(
                Snapshot(false, User(UserA, Library1)),
                Snapshot(false));

            Assert.Empty(plan.ClearUsers);
            Assert.Empty(plan.ReconcileUsers);
        }

        [Fact]
        public void Keep_records_follow_the_user_and_the_item()
        {
            var item = System.Guid.Parse("33333333-3333-3333-3333-333333333333");
            var keeps = KeepRecords.Add(null, UserA, item);
            keeps = KeepRecords.Add(keeps, UserB, item);

            Assert.True(KeepRecords.Contains(keeps, UserA, item));
            Assert.Single(KeepRecords.RemoveUser(keeps, UserA));
            Assert.Empty(KeepRecords.RemoveItem(keeps, item));
        }

        private static SettingsSnapshot Snapshot(bool enabled, params UserLibraries[] users)
        {
            return new SettingsSnapshot(enabled, users);
        }

        private static UserLibraries User(System.Guid userId, params System.Guid[] libraries)
        {
            return new UserLibraries(userId, libraries);
        }
    }
}
