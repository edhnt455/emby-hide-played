using System;
using System.Reflection;
using HarmonyLib;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Model.Logging;

namespace HidePlayed.Patches
{
    internal static class HarmonyInstaller
    {
        public const string Id = "hideplayed.8f4e2c1a";

        private static Harmony _harmony;
        private static ILogger _logger;
        private static int _nfoPatched;

        public static void Install(ILogger logger)
        {
            _logger = logger;
            try
            {
                _harmony = new Harmony(Id);
                PatchVisibility();
                PatchNfoIfLoaded();
                AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
            }
            catch (Exception ex)
            {
                logger?.ErrorException("安装补丁失败，子项隐藏和 NFO 过滤不会生效。", ex);
            }
        }

        public static void Remove()
        {
            AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            try
            {
                _harmony?.UnpatchAll(Id);
            }
            catch (Exception ex)
            {
                _logger?.ErrorException("卸下补丁失败。", ex);
            }
        }

        private static void OnAssemblyLoad(object sender, AssemblyLoadEventArgs args)
        {
            var assembly = args?.LoadedAssembly;
            if (assembly == null || !string.Equals(assembly.GetName().Name, "NfoMetadata", StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                PatchNfoAssembly(assembly);
            }
            catch (Exception ex)
            {
                _logger?.ErrorException("挂 NFO 标签过滤失败。", ex);
            }
        }

        private static void PatchVisibility()
        {
            var postfix = new HarmonyMethod(typeof(VisibilityPatch).GetMethod(
                nameof(VisibilityPatch.HideChildrenOfHiddenSeries),
                BindingFlags.Public | BindingFlags.Static));
            var user = new[] { typeof(User) };
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Patch(typeof(BaseItem).GetMethod("IsVisible", flags, null, user, null), postfix);
            Patch(typeof(BaseItem).GetMethod("IsVisibleStandalone", flags, null, user, null), postfix);
            _logger?.Info("已挂上季和集的可见性过滤。");
        }

        private static void PatchNfoIfLoaded()
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            for (var index = 0; index < assemblies.Length; index++)
            {
                if (string.Equals(assemblies[index].GetName().Name, "NfoMetadata", StringComparison.Ordinal))
                {
                    PatchNfoAssembly(assemblies[index]);
                    return;
                }
            }

            _logger?.Info("NFO 插件还没加载，等它加载后再过滤标签。");
        }

        private static void PatchNfoAssembly(Assembly assembly)
        {
            if (System.Threading.Interlocked.Exchange(ref _nfoPatched, 1) == 1)
            {
                return;
            }

            var postfix = new HarmonyMethod(typeof(NfoTagPatch).GetMethod(
                nameof(NfoTagPatch.StripSavedTags),
                BindingFlags.Public | BindingFlags.Static));
            var count = 0;
            foreach (var type in assembly.GetTypes())
            {
                var method = type.GetMethod(
                    "GetTagsUsed",
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (method == null)
                {
                    continue;
                }

                Patch(method, postfix);
                count++;
            }

            _logger?.Info("已挂上 NFO 标签过滤，共 {0} 处。", count);
        }

        private static void Patch(MethodBase method, HarmonyMethod postfix)
        {
            if (method == null || _harmony == null)
            {
                _logger?.Warn("有一个补丁目标不存在，已跳过。");
                return;
            }

            _harmony.Patch(method, postfix: postfix);
        }
    }
}
