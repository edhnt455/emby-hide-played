using System;

namespace HidePlayed.Rules
{
    public static class TagNames
    {
        public const string Prefix = "hideplayed:";

        public static string ForUser(Guid userId)
        {
            return Prefix + userId.ToString("N");
        }

        public static bool IsOurs(string? tag)
        {
            if (string.IsNullOrEmpty(tag) || !tag.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            return Guid.TryParseExact(tag.Substring(Prefix.Length), "N", out _);
        }
    }
}
