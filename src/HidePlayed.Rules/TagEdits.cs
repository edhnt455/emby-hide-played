using System;
using System.Collections.Generic;

namespace HidePlayed.Rules
{
    public static class TagEdits
    {
        public static bool Contains(IEnumerable<string>? tags, string tag)
        {
            if (tags == null || string.IsNullOrEmpty(tag))
            {
                return false;
            }

            foreach (var candidate in tags)
            {
                if (string.Equals(candidate, tag, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        public static string[] Add(IEnumerable<string>? tags, string tag)
        {
            if (Contains(tags, tag))
            {
                return Copy(tags);
            }

            var list = CopyList(tags);
            list.Add(tag);
            return list.ToArray();
        }

        public static string[] Remove(IEnumerable<string>? tags, string tag)
        {
            if (!Contains(tags, tag))
            {
                return Copy(tags);
            }

            var list = new List<string>();
            foreach (var candidate in tags!)
            {
                if (!string.Equals(candidate, tag, StringComparison.Ordinal))
                {
                    list.Add(candidate);
                }
            }

            return list.ToArray();
        }

        private static string[] Copy(IEnumerable<string>? tags)
        {
            return CopyList(tags).ToArray();
        }

        private static List<string> CopyList(IEnumerable<string>? tags)
        {
            var list = new List<string>();
            if (tags == null)
            {
                return list;
            }

            foreach (var tag in tags)
            {
                if (!string.IsNullOrEmpty(tag))
                {
                    list.Add(tag);
                }
            }

            return list;
        }
    }
}
