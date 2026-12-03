using System;
using System.Collections.Generic;
using HidePlayed.Host;
using HidePlayed.Ui;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Plugins;
using MediaBrowser.Model.Logging;
using MediaBrowser.Model.Plugins.UI;
using MediaBrowser.Model.Serialization;

namespace HidePlayed
{
    public class Plugin : BasePlugin<PluginConfiguration>, IHasUIPages, IServerEntryPoint, IDisposable
    {
        private readonly Guid _id = new Guid("8f4e2c1a-6b7d-4e9f-a1c3-5d6e7f8091ab");
        private IReadOnlyCollection<IPluginUIPageController> _pages;

        public Plugin(
            IApplicationPaths applicationPaths,
            IXmlSerializer xmlSerializer,
            ILibraryManager libraryManager,
            IUserManager userManager,
            IUserDataManager userDataManager,
            ILogManager logManager)
            : base(applicationPaths, xmlSerializer)
        {
            DependencyLoader.Initialize();
            Instance = this;
            var logger = logManager.GetLogger("已看完隐藏");
            Host = new PluginHost(libraryManager, userManager, userDataManager, logger);
        }

        public static Plugin Instance { get; private set; }

        internal PluginHost Host { get; }

        public override Guid Id => _id;

        public override string Name => "已看完隐藏";

        public override string Description => "按用户隐藏已看完的电影，以及全部正片都已看完的剧。";

        public IReadOnlyCollection<IPluginUIPageController> UIPageControllers
        {
            get
            {
                if (_pages == null)
                {
                    _pages = new IPluginUIPageController[]
                    {
                        new SettingsPageController(this),
                        new ItemsPageController(this)
                    };
                }

                return _pages;
            }
        }

        internal string UiPluginId
        {
            get
            {
                var id = GetPluginInfo()?.Id;
                return string.IsNullOrEmpty(id) ? Id.ToString("N") : id;
            }
        }

        public void Run()
        {
            Host.Start();
        }

        public void Dispose()
        {
            Host.Dispose();
        }

        public override void OnUninstalling()
        {
            try
            {
                Host.Uninstall();
            }
            catch (Exception)
            {
                // 卸除失败也要继续走 Emby 的卸载，避免插件卸不掉。
            }

            base.OnUninstalling();
        }
    }
}
