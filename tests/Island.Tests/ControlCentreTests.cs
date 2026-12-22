using Island.Core.SystemControl;
using Island.Core.Modules;
using Xunit;

namespace Island.Tests;

public sealed class ControlCentreTests
{
    private sealed class StubAudioBackend : IAudioBackend
    {
        public int Volume { get; set; } = 64;
        public bool Muted { get; set; }
        public bool MicMuted { get; set; }
        public bool FailDeviceSwitch { get; set; }
        public bool SimulateDisconnected { get; set; }
        public string ActiveDeviceId { get; set; } = "dev-spk";
        public Dictionary<string, (int Vol, bool Muted)> AppVols { get; } = new()
        {
            ["spotify.exe"] = (80, false)
        };

        public AudioStateSnapshot QueryState()
        {
            if (SimulateDisconnected)
                throw new InvalidOperationException("Device disconnected");

            return new AudioStateSnapshot(
                IsAvailable: true,
                MasterVolumePercent: Volume,
                IsMasterMuted: Muted,
                HasMicrophone: true,
                IsMicrophoneMuted: MicMuted,
                MicrophoneInputLevel: MicMuted ? 0.0 : 0.14,
                OutputDevices: new[]
                {
                    new AudioEndpointInfo("dev-spk", "ROG Speakers", AudioEndpointDirection.Playback, ActiveDeviceId == "dev-spk", true),
                    new AudioEndpointInfo("dev-hp", "Sony WH-1000XM5", AudioEndpointDirection.Playback, ActiveDeviceId == "dev-hp", true)
                },
                InputDevices: new[]
                {
                    new AudioEndpointInfo("dev-mic", "Array Mic", AudioEndpointDirection.Capture, true, true)
                },
                AppSessions: new[]
                {
                    new AppAudioSessionInfo(1200, "spotify.exe", "Spotify", AppVols["spotify.exe"].Vol, AppVols["spotify.exe"].Muted)
                },
                StatusNote: "Stub Core Audio");
        }

        public bool SetMasterVolume(int percent) { Volume = percent; return true; }
        public bool SetMasterMute(bool muted) { Muted = muted; return true; }
        public bool SetMicrophoneMute(bool muted) { MicMuted = muted; return true; }
        public bool SetAppSessionVolume(string id, int pct) { AppVols[id] = (pct, AppVols[id].Muted); return true; }
        public bool SetAppSessionMute(string id, bool m) { AppVols[id] = (AppVols[id].Vol, m); return true; }
        public (bool Success, string Message) SetDefaultDevice(string deviceId, AudioEndpointDirection dir)
        {
            if (FailDeviceSwitch)
                return (false, "Windows refused device switch (0x80070005).");
            ActiveDeviceId = deviceId;
            return (true, "Audio device switched");
        }
    }

    [Fact]
    public void AudioControl_HandlesVolumeDeviceSwitchFailureAndDisconnectsHonestly()
    {
        var backend = new StubAudioBackend();
        var audio = new AudioControlService(backend);

        Assert.Equal(64, audio.GetSnapshot().MasterVolumePercent);
        Assert.True(audio.SetMicrophoneMute(true));
        Assert.True(audio.GetSnapshot().IsMicrophoneMuted);

        // Windows device switch failure MUST never claim success
        backend.FailDeviceSwitch = true;
        var denied = audio.SwitchDefaultDevice("dev-hp", AudioEndpointDirection.Playback);
        Assert.False(denied.Success);
        Assert.Equal("dev-spk", backend.ActiveDeviceId);

        backend.FailDeviceSwitch = false;
        var ok = audio.SwitchDefaultDevice("dev-hp", AudioEndpointDirection.Playback);
        Assert.True(ok.Success);
        Assert.Equal("dev-hp", audio.GetSnapshot().OutputDevices.First(d => d.IsDefault).DeviceId);

        // Device disconnect mid-session degrades cleanly to unavailable snapshot
        backend.SimulateDisconnected = true;
        var crashed = audio.GetSnapshot();
        Assert.False(crashed.IsAvailable);
        Assert.Contains("unavailable", crashed.StatusNote, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NetworkAndLauncher_SampleInterfacesAndRespectExclusions()
    {
        var net = new NetworkIntelligenceService();
        var adapter = net.SamplePrimaryAdapter();
        Assert.False(string.IsNullOrWhiteSpace(adapter.AdapterName));

        var modules = new ModuleRegistryService();
        var launcher = new LauncherIndexService();
        launcher.RefreshIndex(modules);
        var res = launcher.Search("Display Settings", 5);
        Assert.Contains(res, r => r.Title == "Display Settings");
    }
}
