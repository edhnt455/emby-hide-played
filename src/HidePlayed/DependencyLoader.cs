using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;

namespace HidePlayed
{
    internal static class DependencyLoader
    {
        private const string HarmonyName = "0Harmony";
        private const string ResourceName = "HidePlayed.Dependencies.0Harmony.dll";
        private static readonly object LoadGate = new object();
        private static int _once;

        internal static void Initialize()
        {
            if (Interlocked.Exchange(ref _once, 1) == 1)
            {
                return;
            }

            try
            {
                AppDomain.CurrentDomain.AssemblyResolve += ResolveDomain;
                var context = CurrentLoadContext();
                if (context != null)
                {
                    HookResolving(context);
                }

                if (FindLoaded() == null)
                {
                    LoadHarmony(context);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[已看完隐藏] 准备 Harmony 失败：" + ex.GetType().Name);
            }
        }

        private static Assembly ResolveDomain(object sender, ResolveEventArgs args)
        {
            AssemblyName name;
            try
            {
                name = new AssemblyName(args.Name);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is FileLoadException)
            {
                return null;
            }

            if (!string.Equals(name.Name, HarmonyName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return FindLoaded() ?? LoadHarmony(CurrentLoadContext());
        }

        private static object CurrentLoadContext()
        {
            var contextType = Type.GetType("System.Runtime.Loader.AssemblyLoadContext, System.Runtime.Loader");
            var getLoadContext = contextType?.GetMethod("GetLoadContext", new[] { typeof(Assembly) });
            return getLoadContext?.Invoke(null, new object[] { typeof(DependencyLoader).Assembly });
        }

        private static void HookResolving(object context)
        {
            var resolving = context.GetType().GetEvent("Resolving");
            if (resolving == null)
            {
                return;
            }

            var contextParameter = Expression.Parameter(context.GetType(), "context");
            var nameParameter = Expression.Parameter(typeof(AssemblyName), "name");
            var body = Expression.Call(
                typeof(DependencyLoader).GetMethod(nameof(ResolveContext), BindingFlags.NonPublic | BindingFlags.Static),
                Expression.Convert(contextParameter, typeof(object)),
                nameParameter);
            var handler = Expression.Lambda(resolving.EventHandlerType, body, contextParameter, nameParameter).Compile();
            resolving.AddEventHandler(context, handler);
        }

        private static Assembly ResolveContext(object context, AssemblyName name)
        {
            if (name == null || !string.Equals(name.Name, HarmonyName, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return FindLoaded() ?? LoadHarmony(context);
        }

        private static Assembly FindLoaded()
        {
            var loaded = FindIn(AppDomain.CurrentDomain.GetAssemblies());
            if (loaded != null)
            {
                return loaded;
            }

            var contextType = Type.GetType("System.Runtime.Loader.AssemblyLoadContext, System.Runtime.Loader");
            var all = contextType?.GetProperty("All", BindingFlags.Public | BindingFlags.Static);
            if (!(all?.GetValue(null) is IEnumerable contexts))
            {
                return null;
            }

            foreach (var context in contexts)
            {
                var assemblies = context.GetType().GetProperty("Assemblies")?.GetValue(context) as IEnumerable<Assembly>;
                loaded = FindIn(assemblies);
                if (loaded != null)
                {
                    return loaded;
                }
            }

            return null;
        }

        private static Assembly FindIn(IEnumerable<Assembly> assemblies)
        {
            if (assemblies == null)
            {
                return null;
            }

            foreach (var assembly in assemblies)
            {
                if (string.Equals(assembly.GetName().Name, HarmonyName, StringComparison.OrdinalIgnoreCase))
                {
                    return assembly;
                }
            }

            return null;
        }

        private static Assembly LoadHarmony(object context)
        {
            if (!System.Threading.Monitor.TryEnter(LoadGate))
            {
                return FindLoaded();
            }

            try
            {
                return LoadHarmonyCore(context);
            }
            finally
            {
                System.Threading.Monitor.Exit(LoadGate);
            }
        }

        private static Assembly LoadHarmonyCore(object context)
        {
            var existing = FindLoaded();
            if (existing != null)
            {
                return existing;
            }

            using (var stream = typeof(DependencyLoader).Assembly.GetManifestResourceStream(ResourceName))
            {
                if (stream == null)
                {
                    Console.WriteLine("[已看完隐藏] 没有嵌入 0Harmony。");
                    return null;
                }

                if (context != null)
                {
                    var load = context.GetType().GetMethod("LoadFromStream", new[] { typeof(Stream) });
                    if (load != null)
                    {
                        return (Assembly)load.Invoke(context, new object[] { stream });
                    }
                }

                using (var memory = new MemoryStream())
                {
                    stream.CopyTo(memory);
                    return Assembly.Load(memory.ToArray());
                }
            }
        }
    }
}
