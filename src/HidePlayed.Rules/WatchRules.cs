using System.Collections.Generic;

namespace HidePlayed.Rules
{
    public sealed class EpisodeFact
    {
        public EpisodeFact(string id, int? seasonNumber, int? episodeNumber, bool played, bool isMain)
        {
            Id = id ?? string.Empty;
            SeasonNumber = seasonNumber;
            EpisodeNumber = episodeNumber;
            Played = played;
            IsMain = isMain;
        }

        public string Id { get; }
        public int? SeasonNumber { get; }
        public int? EpisodeNumber { get; }
        public bool Played { get; }
        public bool IsMain { get; }
    }

    public readonly struct WatchDecision
    {
        public WatchDecision(bool hide, bool dropKeep)
        {
            Hide = hide;
            DropKeep = dropKeep;
        }

        public bool Hide { get; }
        public bool DropKeep { get; }
    }

    public static class WatchRules
    {
        public static bool IsMainEpisode(bool virtualLocation, bool virtualItem, bool missing, bool hasExtraType, bool hasFile)
        {
            return !virtualLocation && !virtualItem && !missing && !hasExtraType && hasFile;
        }

        public static bool IsMainMovie(bool virtualLocation, bool virtualItem, bool hasFile)
        {
            return !virtualLocation && !virtualItem && hasFile;
        }

        public static WatchDecision DecideSeries(IReadOnlyList<EpisodeFact> episodes, bool hasKeep)
        {
            var playedByGroup = new Dictionary<string, bool>();
            foreach (var episode in episodes)
            {
                if (!episode.IsMain)
                {
                    continue;
                }

                var key = episode.SeasonNumber.HasValue && episode.EpisodeNumber.HasValue
                    ? "n:" + episode.SeasonNumber.Value + ":" + episode.EpisodeNumber.Value
                    : "id:" + episode.Id;
                var played = episode.Played;
                if (playedByGroup.TryGetValue(key, out var alreadyPlayed))
                {
                    played = alreadyPlayed || played;
                }

                playedByGroup[key] = played;
            }

            if (playedByGroup.Count == 0)
            {
                return new WatchDecision(false, false);
            }

            foreach (var played in playedByGroup.Values)
            {
                if (!played)
                {
                    return new WatchDecision(false, true);
                }
            }

            return hasKeep
                ? new WatchDecision(false, false)
                : new WatchDecision(true, false);
        }

        public static WatchDecision DecideMovie(bool isMainFile, bool played, bool hasKeep)
        {
            if (!isMainFile)
            {
                return new WatchDecision(false, false);
            }

            if (!played)
            {
                return new WatchDecision(false, true);
            }

            return hasKeep
                ? new WatchDecision(false, false)
                : new WatchDecision(true, false);
        }
    }
}
