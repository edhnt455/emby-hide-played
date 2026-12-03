using System;
using MediaBrowser.Model.Plugins;

namespace HidePlayed
{
    public class PluginConfiguration : BasePluginConfiguration
    {
        public bool Enabled { get; set; }

        public UserLibraryScope[] Users { get; set; } = Array.Empty<UserLibraryScope>();

        public KeepVisibleRecord[] Keeps { get; set; } = Array.Empty<KeepVisibleRecord>();
    }

    public class UserLibraryScope
    {
        public Guid UserId { get; set; }

        public Guid[] LibraryIds { get; set; } = Array.Empty<Guid>();
    }

    public class KeepVisibleRecord
    {
        public Guid UserId { get; set; }

        public Guid ItemId { get; set; }
    }
}
