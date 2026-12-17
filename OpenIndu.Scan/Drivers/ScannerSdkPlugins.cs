using System.Reflection;
using System.Runtime.Loader;
using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

/// <summary>Extension contract for optional native vendor SDK integrations.</summary>
public interface IScannerSdkPlugin
{
    string PluginId { get; }
    string DisplayName { get; }
    string Brand { get; }
    int ApiMajorVersion { get; }
    IReadOnlyList<string> Models { get; }
    void ApplyDefaults(ScannerChannelConfig config);
    IScannerChannel CreateChannel(ScannerChannelConfig config);
}

/// <summary>Discovers optional vendor SDK plugins under plugins/scanners.</summary>
public static class ScannerSdkPlugins
{
    public const int ApiMajorVersion = 1;
    public static string PluginDirectory => Path.Combine(AppContext.BaseDirectory, "plugins", "scanners");

    private static readonly object Gate = new();
    private static readonly List<IScannerSdkPlugin> Plugins = [];
    private static readonly List<PluginLoadContext> Contexts = [];
    private static bool _loaded;

    public static IReadOnlyList<IScannerSdkPlugin> Available
    {
        get { EnsureLoaded(); lock (Gate) return Plugins.ToArray(); }
    }

    public static IReadOnlyList<IScannerSdkPlugin> ForBrand(string brand) => Available
        .Where(plugin => plugin.Brand.Equals(brand, StringComparison.OrdinalIgnoreCase))
        .OrderBy(plugin => plugin.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();

    public static IScannerSdkPlugin Resolve(string pluginId)
    {
        var plugin = Available.FirstOrDefault(item => item.PluginId.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
        return plugin ?? throw new InvalidOperationException(
            TrF("未找到扫码器 SDK 插件「{0}」。请将对应的 *ScannerSdk.dll 及厂商 SDK 依赖放入 {1} 下的独立子目录。", pluginId, PluginDirectory));
    }

    private static void EnsureLoaded()
    {
        lock (Gate)
        {
            if (_loaded) return;
            _loaded = true;
            if (!Directory.Exists(PluginDirectory)) return;
            foreach (var path in Directory.EnumerateFiles(PluginDirectory, "*.ScannerSdk.dll", SearchOption.AllDirectories))
            {
                PluginLoadContext? context = null;
                try
                {
                    context = new PluginLoadContext(path);
                    var assembly = context.LoadFromAssemblyPath(Path.GetFullPath(path));
                    var pluginTypes = assembly.GetTypes().Where(type => !type.IsAbstract && !type.IsInterface &&
                        typeof(IScannerSdkPlugin).IsAssignableFrom(type)).ToArray();
                    if (pluginTypes.Length != 1)
                        throw new InvalidOperationException(TrF("插件程序集必须且只能实现一个 IScannerSdkPlugin 类型，实际为 {0} 个", pluginTypes.Length));
                    if (Activator.CreateInstance(pluginTypes[0]) is not IScannerSdkPlugin plugin)
                        throw new InvalidOperationException(TrF("无法创建插件类型 {0}", pluginTypes[0].FullName));
                    Register(plugin, path);
                    Contexts.Add(context);
                }
                catch (Exception ex)
                {
                    context?.Unload();
                    Logger.Warn($"扫码器 SDK 插件加载失败「{Path.GetFileName(path)}」: {ex.GetBaseException().Message}");
                }
            }
        }
    }

    private static void Register(IScannerSdkPlugin plugin, string source)
    {
        if (plugin.ApiMajorVersion != ApiMajorVersion)
            throw new InvalidOperationException(TrF("插件 API 主版本 {0} 与宿主版本 {1} 不兼容", plugin.ApiMajorVersion, ApiMajorVersion));
        if (string.IsNullOrWhiteSpace(plugin.PluginId) || string.IsNullOrWhiteSpace(plugin.Brand) ||
            string.IsNullOrWhiteSpace(plugin.DisplayName) || plugin.Models.Count == 0 || plugin.Models.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException(Tr("插件标识、品牌、显示名称和型号列表均不能为空"));
        if (Plugins.Any(existing => existing.PluginId.Equals(plugin.PluginId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(TrF("插件 ID 重复: {0}", plugin.PluginId));
        Plugins.Add(plugin);
        Logger.Info($"已加载扫码器 SDK 插件 {plugin.DisplayName} ({plugin.Brand}),来源 {source}");
    }

    private sealed class PluginLoadContext(string pluginPath) : AssemblyLoadContext(isCollectible: true)
    {
        private readonly AssemblyDependencyResolver _resolver = new(pluginPath);

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var contract = typeof(IScannerSdkPlugin).Assembly;
            if (AssemblyName.ReferenceMatchesDefinition(assemblyName, contract.GetName())) return contract;
            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            return path is null ? null : LoadFromAssemblyPath(path);
        }

        protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        {
            var path = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
            return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
        }
    }
}
