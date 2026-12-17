using System.Text.Json;
using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;
using Xunit;

namespace OpenIndu.Scan.Tests;

/// <summary>参数设置按页保存:每一页只校验自己的内容,整体能不能运行留给启动自动扫码时检查。</summary>
public sealed class SettingsSectionValidationTests
{
    private static AppConfig ListenerConfig() => new()
    {
        ScanMode = "Listener",
        Plc = new PlcConfig
        {
            HeartbeatEnabled = false,
            WordRules = [new() { Name = "上料", RequestAddress = "D110", ResultAddress = "D111", ScannerIds = ["a"] }],
        },
        Scanners = [new() { DeviceId = "a", Name = "上料" }, new() { DeviceId = "b", Name = "下料" }],
    };

    [Fact]
    public void EachPage_SavesOnItsOwn_EvenWhenTheWholeConfigCannotRunYet()
    {
        var config = ListenerConfig(); // 监听模式下「下料」还没绑定工位:整体不能启动,但四页各自没有问题
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Scanners));
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Plc));
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Rules));
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Runtime));
        var strict = PlcLinks.FindError(config, null);
        Assert.Equal(ConfigSection.Rules, strict?.Section);
        Assert.Contains("下料", strict?.Message);
        Assert.Throws<ArgumentException>(() => PlcLinks.Validate(config)); // 启动自动扫码前仍会被拦下
    }

    [Fact]
    public void Errors_NameThePageTheyBelongTo()
    {
        var config = new AppConfig
        {
            Plc = new PlcConfig
            {
                Ip = "  ", Port = 70000, HeartbeatEnabled = false,
                WordRules = [new() { Name = "上料", RequestAddress = "x", ResultAddress = "D111", ScannerIds = ["a"] }],
            },
            Scanners = [new() { DeviceId = "a", Name = "上料" }],
        };
        Assert.Equal(ConfigSection.Plc, PlcLinks.FindError(config, ConfigSection.Plc)?.Section);
        Assert.Equal(ConfigSection.Plc, PlcLinks.FindError(config, null)?.Section);
        config.Plc.Ip = "10.0.0.1";
        config.Plc.Port = 102;
        config.Plc.Protocol = "S7";
        config.Plc.WordRules[0].ResultAddress = "DB1.DBW2";
        var rules = PlcLinks.FindError(config, ConfigSection.Rules);
        Assert.Equal(ConfigSection.Rules, rules?.Section); // 工位地址写成了三菱格式,与当前协议不符
        config.Plc.WordRules[0].RequestAddress = "DB1.DBW0";
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Rules));
        PlcLinks.Validate(config);
    }

    [Fact]
    public void Rule_MayPointAtAScannerThatIsNotSavedYet()
    {
        var config = ListenerConfig();
        config.Plc.WordRules[0].ScannerIds = ["not-saved-yet"];
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Rules)); // 工位页可以先存,之后再去保存扫码器
        Assert.Equal(ConfigSection.Rules, PlcLinks.FindError(config, null)?.Section);
    }

    [Fact]
    public void RulesPage_MayBeSavedEmpty_UntilAutoScanStarts()
    {
        var config = new AppConfig
        {
            Scanners = [new() { DeviceId = "a", Name = "上料" }],
        };
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Rules));
        Assert.Equal(ConfigSection.Rules, PlcLinks.FindError(config, null)?.Section);
    }

    [Fact]
    public void DisabledPlc_IgnoresConnectionFields()
    {
        var config = new AppConfig { Plc = new PlcConfig { Enabled = false, Ip = "", Port = 0 } };
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Plc));
        PlcLinks.Validate(config);
    }

    [Fact]
    public void BitTriggerFields_AreGoneFromTheConfig()
    {
        // 位触发模式已移除:配置里不再有这些字段,旧配置文件里的同名节也会被忽略
        var json = JsonSerializer.Serialize(new AppConfig());
        Assert.DoesNotContain("TriggerDevice", json);
        Assert.DoesNotContain("CompleteDevice", json);
        Assert.DoesNotContain("OkDevice", json);
        Assert.DoesNotContain("UseWordRules", json);
        var legacy = JsonSerializer.Deserialize<AppConfig>(
            "{\"Plc\":{\"TriggerDevice\":\"X20\",\"CompleteDevice\":\"Y20\",\"UseWordRules\":false}}",
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.NotNull(legacy);
        Assert.Equal("Mc3E", legacy!.Plc.Protocol);
    }

    [Fact]
    public void FreshDefaultConfig_IsRunnableInSimulation()
    {
        // 位触发模式移除后,触发只走字寄存器工位:开箱配置必须自带一个绑定默认扫码枪的工位,
        // 否则新装的机器无法「启动自动」。心跳默认地址不能和工位点位撞。
        var config = new AppConfig();
        PlcLinks.Validate(config);
        var rule = Assert.Single(config.Plc.WordRules);
        Assert.Contains(config.Scanners[0].DeviceId, rule.ScannerIds);
        Assert.NotEqual(rule.RequestAddress, config.Plc.HeartbeatDevice);
        Assert.NotEqual(rule.ResultAddress, config.Plc.HeartbeatDevice);
        Assert.IsType<SimWordPlcLink>(PlcLinks.Create(config));
    }

    [Fact]
    public void LegacyHeartbeatD100_MovesWhenDefaultWordRuleIsAdded()
    {
        var config = new AppConfig
        {
            Plc = new PlcConfig { HeartbeatDevice = "D100", WordRules = [] },
        };

        config.EnsureDefaultWordRule();

        Assert.Equal(AppConfig.DefaultHeartbeatDevice, config.Plc.HeartbeatDevice);
        Assert.Null(PlcLinks.FindError(config, ConfigSection.Plc));
    }

    [Fact]
    public void NoProtocolNamedGateway_IsAcceptedAnyMore()
    {
        var config = new AppConfig { Plc = new PlcConfig { Protocol = "Plc4xGateway", Ip = "127.0.0.1" } };
        Assert.Equal(ConfigSection.Plc, PlcLinks.FindError(config, ConfigSection.Plc)?.Section);
    }
}
