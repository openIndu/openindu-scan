using OpenIndu.Scan.Core;
using static OpenIndu.Scan.Core.Strings;

namespace OpenIndu.Scan.Drivers;

/// <summary>设备适配器负责声明型号、默认参数并创建统一通道。</summary>
public interface IScannerDriver
{
    string Brand { get; }
    IReadOnlyList<string> Models { get; }
    void ApplyDefaults(ScannerChannelConfig config);
    IScannerChannel Create(ScannerChannelConfig config);
}

public static class ScannerDrivers
{
    /// <summary>
    /// 型号列表最后一位的通配项"其他":表示"这个品牌、但没有列出的型号",只套品牌级预设。
    /// 它是写进配置文件的值,所以各语言下都存这同一个值,界面上显示时再翻译。
    /// </summary>
    public const string AnyModel = "其他";

    private sealed class TcpDriver(string brand, string[] models) : IScannerDriver
    {
        public string Brand => brand;
        public IReadOnlyList<string> Models => models;
        public void ApplyDefaults(ScannerChannelConfig config) => ScannerPresets.Apply(config, Brand, config.Model);
        public IScannerChannel Create(ScannerChannelConfig config) => config.Transport == "Serial" ? new SerialScannerChannel(config) : new TcpScannerChannel(config);
    }

    private static readonly IScannerDriver[] Drivers =
    [
        new TcpDriver("Keyence", ["SR-1000", "SR-X100", AnyModel]),
        new TcpDriver("Cognex", ["DM262", "DM262X", "DM280", AnyModel]),
        new TcpDriver("Newland", ["FM600", AnyModel]),
        new TcpDriver("Seuic", ["X5", AnyModel]),
        new TcpDriver("HIKROBOT", ["ID2000", AnyModel]),
        new TcpDriver("SmartMore", ["VSE", AnyModel]),
        new TcpDriver("Generic", [AnyModel]),
    ];

    public static IReadOnlyList<IScannerDriver> Available => Drivers;

    public static IReadOnlyList<string> Brands => Drivers.Select(driver => driver.Brand)
        .Concat(ScannerSdkPlugins.Available.Select(plugin => plugin.Brand))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyList<string> Models(string brand, string transport, string? pluginId = null)
    {
        if (transport.Equals("Sdk", StringComparison.OrdinalIgnoreCase))
        {
            var plugin = string.IsNullOrWhiteSpace(pluginId)
                ? ScannerSdkPlugins.ForBrand(brand).FirstOrDefault()
                : ScannerSdkPlugins.Resolve(pluginId);
            if (plugin != null && !plugin.Brand.Equals(brand, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(TrF("SDK 插件「{0}」属于 {1}，与当前品牌 {2} 不一致", plugin.DisplayName, plugin.Brand, brand));
            return plugin?.Models ?? Array.Empty<string>();
        }
        return ResolveTransportDriver(brand).Models;
    }

    public static void ApplyDefaults(ScannerChannelConfig config)
    {
        if (config.Transport.Equals("Sdk", StringComparison.OrdinalIgnoreCase))
        {
            var plugin = ResolvePlugin(config);
            plugin.ApplyDefaults(config);
            config.SdkPluginId = plugin.PluginId;
            return;
        }
        var brand = config.Brand;
        ResolveTransportDriver(brand).ApplyDefaults(config);
        config.Brand = brand;
    }

    public static IScannerDriver Resolve(string brand) =>
        Drivers.FirstOrDefault(d => string.Equals(d.Brand, brand, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentException(TrF("不支持的扫码器驱动: {0}", brand));

    internal static void Validate(ScannerChannelConfig config)
    {
        if (config.Transport == "Sdk")
        {
            _ = ResolvePlugin(config);
            return;
        }
        ResolveTransportDriver(config.Brand);
        if (config.Transport == "Serial") SerialScannerChannel.Validate(config);
        else if (config.Transport != "Tcp") throw new ArgumentException(TrF("未知扫码器传输方式：{0}", config.Transport));
    }

    public static IScannerChannel Create(ScannerChannelConfig config, bool simulation)
    {
        if (simulation) return new SimScannerChannel(config.Name, config.DeviceId);
        Validate(config);
        return config.Transport switch
        {
            "Sdk" => ResolvePlugin(config).CreateChannel(config),
            _ => ResolveTransportDriver(config.Brand).Create(config),
        };
    }

    private static IScannerSdkPlugin ResolvePlugin(ScannerChannelConfig config)
    {
        var brandPlugins = ScannerSdkPlugins.ForBrand(config.Brand);
        if (string.IsNullOrWhiteSpace(config.SdkPluginId) && brandPlugins.Count > 1)
            throw new InvalidOperationException(TrF("品牌「{0}」安装了多个 SDK 插件，请在参数设置中选择具体 SDK 驱动", config.Brand));
        var plugin = string.IsNullOrWhiteSpace(config.SdkPluginId)
            ? brandPlugins.FirstOrDefault()
            : ScannerSdkPlugins.Resolve(config.SdkPluginId);
        if (plugin == null)
            throw new InvalidOperationException(TrF("品牌「{0}」没有已安装的厂商 SDK 插件。请将对应插件和厂商 SDK 依赖放入 {1}。", config.Brand, ScannerSdkPlugins.PluginDirectory));
        if (!plugin.Brand.Equals(config.Brand, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(TrF("SDK 插件「{0}」属于 {1}，与当前品牌 {2} 不一致", plugin.DisplayName, plugin.Brand, config.Brand));
        return plugin;
    }

    private static IScannerDriver ResolveTransportDriver(string brand) => Resolve(brand);
}
