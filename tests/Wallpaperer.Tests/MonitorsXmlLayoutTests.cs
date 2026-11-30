using Wallpaperer.Services;

namespace Wallpaperer.Tests;

public class MonitorsXmlLayoutTests
{
    [Fact]
    public void First_configuration_supplies_position_scale_and_primary()
    {
        const string xml = """
            <monitors version="2">
              <configuration>
                <logicalmonitor>
                  <x>0</x>
                  <y>1080</y>
                  <scale>2</scale>
                  <monitor>
                    <monitorspec>
                      <connector>DP-1</connector>
                      <product>Panel</product>
                    </monitorspec>
                    <mode>
                      <width>3840</width>
                      <height>2160</height>
                      <rate>60</rate>
                    </mode>
                  </monitor>
                </logicalmonitor>
                <logicalmonitor>
                  <x>1920</x>
                  <y>0</y>
                  <scale>1</scale>
                  <primary>yes</primary>
                  <monitor>
                    <monitorspec>
                      <connector>HDMI-1</connector>
                      <product>Desk</product>
                    </monitorspec>
                    <mode>
                      <width>1920</width>
                      <height>1080</height>
                      <rate>60</rate>
                    </mode>
                  </monitor>
                </logicalmonitor>
              </configuration>
              <configuration>
                <logicalmonitor>
                  <x>9</x>
                  <y>9</y>
                  <scale>1</scale>
                  <monitor>
                    <monitorspec><connector>IGNORE</connector></monitorspec>
                    <mode><width>800</width><height>600</height></mode>
                  </monitor>
                </logicalmonitor>
              </configuration>
            </monitors>
            """;

        var devices = MonitorsXmlLayout.Parse(xml);
        var byConnector = devices.ToDictionary(device => device.Connector);

        Assert.Equal(2, devices.Count);
        Assert.Equal((0, 1080, 1920, 1080), (byConnector["DP-1"].X, byConnector["DP-1"].Y, byConnector["DP-1"].Width, byConnector["DP-1"].Height));
        Assert.Equal(3840, byConnector["DP-1"].ModeWidth);
        Assert.Equal(2, byConnector["DP-1"].Scale);
        Assert.Equal("Panel", byConnector["DP-1"].DisplayName);
        Assert.False(byConnector["DP-1"].IsPrimary);
        Assert.True(byConnector["HDMI-1"].IsPrimary);
        Assert.DoesNotContain(devices, device => device.Connector == "IGNORE");
    }

    [Fact]
    public async Task A_blocked_display_call_stays_on_Mutter()
    {
        var source = new MutterMonitorLayoutSource(new DeniedRunner());
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => source.LoadAsync(CancellationToken.None));
        Assert.Contains("Permission denied", error.Message);
    }

    private sealed class DeniedRunner : IProcessRunner
    {
        public Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken) =>
            Task.FromResult(new ProcessResult(1, "", "Permission denied"));
    }
}
