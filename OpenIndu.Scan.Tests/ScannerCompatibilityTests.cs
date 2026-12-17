using OpenIndu.Scan.Core;
using OpenIndu.Scan.Drivers;

namespace OpenIndu.Scan.Tests;

public class ScannerCompatibilityTests
{
    [Fact]
    public void VendorChoices_IncludeRequiredBrands()
    {
        Assert.Equal(new[] { "Keyence", "Cognex", "Newland", "Seuic", "HIKROBOT", "SmartMore", "Generic" }, ScannerDrivers.Available.Select(x => x.Brand));
    }

    [Theory]
    [InlineData("Zebra")]
    [InlineData("Datalogic")]
    [InlineData("SICK")]
    [InlineData("Honeywell")]
    [InlineData("Omron")]
    public void UnsupportedVendor_MustUseExplicitGenericTcp(string brand)
    {
        Assert.Throws<ArgumentException>(() => ScannerDrivers.Resolve(brand));
        var generic = new ScannerChannelConfig { Brand = "Generic", Model = "Other" };
        using var channel = ScannerDrivers.Create(generic, false);
        Assert.IsType<TcpScannerChannel>(channel);
    }

    [Theory]
    [InlineData("Newland")]
    [InlineData("Seuic")]
    [InlineData("HIKROBOT")]
    [InlineData("SmartMore")]
    public void ConfigurableBrands_UseGenericTransportWithoutInventingVendorCommand(string brand)
    {
        var config = new ScannerChannelConfig { Brand = brand, Model = "其他" };
        ScannerDrivers.Resolve(brand).ApplyDefaults(config);
        Assert.Equal("Passive", config.Mode);
        Assert.Empty(config.TriggerCommand);
        using var channel = ScannerDrivers.Create(config, false);
        Assert.IsType<TcpScannerChannel>(channel);
    }

    [Fact]
    public void CognexPreset_UsesDocumentedDmccFraming()
    {
        var config = new ScannerChannelConfig();
        ScannerPresets.Apply(config, "Cognex", "DM262X");
        Assert.Equal(23, config.Port);
        Assert.Equal("Command", config.Mode);
        Assert.Equal("||>TRIGGER ON\r\n", config.TriggerCommand);
        Assert.Equal("\r\n", config.Terminator);
        Assert.Equal("ASCII", config.EncodingName);
    }
}
