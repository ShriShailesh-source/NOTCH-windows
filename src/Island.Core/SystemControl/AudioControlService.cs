using System.Diagnostics;
using System.Runtime.InteropServices;
using Island.Core.Services;

namespace Island.Core.SystemControl;

public enum AudioEndpointDirection
{
    Playback = 0,
    Capture = 1
}

public sealed record AudioEndpointInfo(
    string DeviceId,
    string FriendlyName,
    AudioEndpointDirection Direction,
    bool IsDefault,
    bool IsActive);

public sealed record AppAudioSessionInfo(
    int ProcessId,
    string SessionIdentifier,
    string DisplayName,
    int VolumePercent,
    bool IsMuted);

public sealed record AudioStateSnapshot(
    bool IsAvailable,
    int MasterVolumePercent,
    bool IsMasterMuted,
    bool HasMicrophone,
    bool IsMicrophoneMuted,
    double? MicrophoneInputLevel,
    IReadOnlyList<AudioEndpointInfo> OutputDevices,
    IReadOnlyList<AudioEndpointInfo> InputDevices,
    IReadOnlyList<AppAudioSessionInfo> AppSessions,
    string StatusNote);

/// <summary>The few values that are cheap enough to read several times a second.</summary>
public sealed record AudioQuickState(string OutputId, string OutputName, int Volume, bool Muted, bool HasMic, bool MicMuted);

public interface IAudioBackend
{
    AudioQuickState? QueryQuick() => null;
    AudioStateSnapshot QueryState();
    bool SetMasterVolume(int percent);
    bool SetMasterMute(bool muted);
    bool SetMicrophoneMute(bool muted);
    bool SetAppSessionVolume(string sessionIdentifier, int percent);
    bool SetAppSessionMute(string sessionIdentifier, bool muted);
    (bool Success, string Message) SetDefaultDevice(string deviceId, AudioEndpointDirection direction);
}

/// <summary>
/// Real Windows Core Audio controller with safe COM cleanup, disconnected-device resilience,
/// per-app audio session mixer, and honest failure reporting when Windows rejects a change.
/// </summary>
public sealed class AudioControlService
{
    private readonly IAudioBackend _backend;

    public AudioControlService(IAudioBackend? customBackend = null)
    {
        _backend = customBackend ?? new WindowsCoreAudioBackend();
    }

    public AudioStateSnapshot GetSnapshot()
    {
        try
        {
            return _backend.QueryState();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Audio snapshot failed safely: {ex.Message}");
            return new AudioStateSnapshot(
                IsAvailable: false,
                MasterVolumePercent: 0,
                IsMasterMuted: false,
                HasMicrophone: false,
                IsMicrophoneMuted: false,
                MicrophoneInputLevel: null,
                OutputDevices: Array.Empty<AudioEndpointInfo>(),
                InputDevices: Array.Empty<AudioEndpointInfo>(),
                AppSessions: Array.Empty<AppAudioSessionInfo>(),
                StatusNote: "Sound controls are unavailable right now");
        }
    }

    public AudioQuickState? GetQuickState()
    {
        try
        {
            return _backend.QueryQuick();
        }
        catch
        {
            return null;
        }
    }

    public bool SetMasterVolume(int percent) => _backend.SetMasterVolume(Math.Clamp(percent, 0, 100));
    public bool SetMasterMute(bool muted) => _backend.SetMasterMute(muted);
    public bool SetMicrophoneMute(bool muted) => _backend.SetMicrophoneMute(muted);
    public bool SetAppVolume(string sessionId, int percent) => _backend.SetAppSessionVolume(sessionId, Math.Clamp(percent, 0, 100));
    public bool SetAppMute(string sessionId, bool muted) => _backend.SetAppSessionMute(sessionId, muted);
    public (bool Success, string Message) SwitchDefaultDevice(string deviceId, AudioEndpointDirection direction)
        => _backend.SetDefaultDevice(deviceId, direction);
}

internal sealed class WindowsCoreAudioBackend : IAudioBackend
{
    private const uint CLSCTX_ALL = 23;
    private const int STGM_READ = 0;
    private const int DEVICE_STATE_ACTIVE = 1;
    private const int EDataFlow_Render = 0;
    private const int EDataFlow_Capture = 1;
    private const int ERole_Console = 0;
    private const int ERole_Multimedia = 1;
    private const int ERole_Communications = 2;

    private static readonly PropertyKey PKeyDeviceFriendlyName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);

    public AudioStateSnapshot QueryState()
    {
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = CreateEnumerator();
            var (masterVol, masterMute, outputs, sessions) = ReadEndpointGroup(enumerator, EDataFlow_Render);
            var (micAvail, _, micMute, inputs, micPeak) = ReadCaptureGroup(enumerator);

            return new AudioStateSnapshot(
                IsAvailable: outputs.Count > 0 || inputs.Count > 0,
                MasterVolumePercent: masterVol,
                IsMasterMuted: masterMute,
                HasMicrophone: micAvail,
                IsMicrophoneMuted: micMute,
                MicrophoneInputLevel: micPeak,
                OutputDevices: outputs,
                InputDevices: inputs,
                AppSessions: sessions,
                StatusNote: outputs.Count > 0 ? "Windows Core Audio Active" : "No speakers or headphones found");
        }
        finally
        {
            ReleaseCom(enumerator);
        }
    }

    public AudioQuickState? QueryQuick()
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? output = null;
        IMMDevice? mic = null;
        IPropertyStore? store = null;
        try
        {
            enumerator = CreateEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow_Render, ERole_Multimedia, out output) != 0 || output is null)
                return null;

            output.GetId(out var id);
            TryReadVolume(output, out int volume, out bool muted);

            string name = "Speakers";
            if (output.OpenPropertyStore(STGM_READ, out store) == 0 && store is not null)
            {
                var key = PKeyDeviceFriendlyName;
                if (store.GetValue(ref key, out var value) == 0)
                {
                    name = value.GetStringValue() ?? name;
                    PropVariantClear(ref value);
                }
            }

            bool hasMic = false, micMuted = false;
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow_Capture, ERole_Communications, out mic) == 0 && mic is not null)
            {
                hasMic = true;
                TryReadVolume(mic, out _, out micMuted);
            }

            return new AudioQuickState(id, name, volume, muted, hasMic, micMuted);
        }
        finally
        {
            ReleaseCom(store);
            ReleaseCom(mic);
            ReleaseCom(output);
            ReleaseCom(enumerator);
        }
    }

    public bool SetMasterVolume(int percent)
    {
        return WithDefaultEndpointVolume(EDataFlow_Render, epv =>
        {
            var guid = Guid.Empty;
            return epv.SetMasterVolumeLevelScalar(percent / 100f, ref guid) == 0;
        });
    }

    public bool SetMasterMute(bool muted)
    {
        return WithDefaultEndpointVolume(EDataFlow_Render, epv =>
        {
            var guid = Guid.Empty;
            return epv.SetMute(muted, ref guid) == 0;
        });
    }

    public bool SetMicrophoneMute(bool muted)
    {
        return WithDefaultEndpointVolume(EDataFlow_Capture, epv =>
        {
            var guid = Guid.Empty;
            return epv.SetMute(muted, ref guid) == 0;
        });
    }

    public bool SetAppSessionVolume(string sessionIdentifier, int percent)
    {
        return WithAppSessionVolume(sessionIdentifier, simple =>
        {
            var guid = Guid.Empty;
            return simple.SetMasterVolume(percent / 100f, ref guid) == 0;
        });
    }

    public bool SetAppSessionMute(string sessionIdentifier, bool muted)
    {
        return WithAppSessionVolume(sessionIdentifier, simple =>
        {
            var guid = Guid.Empty;
            return simple.SetMute(muted, ref guid) == 0;
        });
    }

    private const string CouldNotSwitch = "Couldn't switch to that device. Try it in Windows sound settings";

    public (bool Success, string Message) SetDefaultDevice(string deviceId, AudioEndpointDirection direction)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return (false, "Invalid device identifier.");

        object? policyObj = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9"));
            if (type is null)
                return (false, CouldNotSwitch);

            policyObj = Activator.CreateInstance(type);
            if (policyObj is not IPolicyConfigClient policy)
                return (false, CouldNotSwitch);

            int hrConsole = policy.SetDefaultEndpoint(deviceId, ERole_Console);
            int hrMulti = policy.SetDefaultEndpoint(deviceId, ERole_Multimedia);
            int hrComm = policy.SetDefaultEndpoint(deviceId, ERole_Communications);
            if (hrConsole != 0 || hrMulti != 0)
            {
                AppLogger.Warn($"Sound device switch refused (0x{hrConsole:X8}, 0x{hrMulti:X8}).");
                return (false, CouldNotSwitch);
            }

            return (true, hrComm == 0 ? "Audio device switched" : "Primary audio device switched");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"Sound device switch failed: {ex.Message}");
            return (false, CouldNotSwitch);
        }
        finally
        {
            ReleaseCom(policyObj);
        }
    }

    private (int MasterVol, bool MasterMute, List<AudioEndpointInfo> Outputs, List<AppAudioSessionInfo> Sessions) ReadEndpointGroup(
        IMMDeviceEnumerator enumerator,
        int dataFlow)
    {
        int vol = 0;
        bool muted = false;
        string defaultId = string.Empty;
        var endpoints = new List<AudioEndpointInfo>();
        var appSessions = new List<AppAudioSessionInfo>();

        IMMDevice? defDev = null;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(dataFlow, ERole_Multimedia, out defDev) == 0 && defDev is not null)
            {
                defDev.GetId(out defaultId);
                TryReadVolume(defDev, out vol, out muted);
                ReadSessionsFromDevice(defDev, appSessions);
            }
        }
        catch
        {
        }
        finally
        {
            ReleaseCom(defDev);
        }

        EnumerateDevices(enumerator, dataFlow, defaultId, AudioEndpointDirection.Playback, endpoints);
        return (vol, muted, endpoints, appSessions);
    }

    private (bool HasMic, int MicVol, bool MicMute, List<AudioEndpointInfo> Inputs, double? Peak) ReadCaptureGroup(IMMDeviceEnumerator enumerator)
    {
        bool hasMic = false;
        int vol = 0;
        bool muted = false;
        double? peak = null;
        string defaultId = string.Empty;
        var inputs = new List<AudioEndpointInfo>();

        IMMDevice? mic = null;
        try
        {
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow_Capture, ERole_Communications, out mic) == 0 && mic is not null)
            {
                hasMic = true;
                mic.GetId(out defaultId);
                TryReadVolume(mic, out vol, out muted);
                var meterIid = new Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064");
                if (mic.Activate(ref meterIid, CLSCTX_ALL, IntPtr.Zero, out var meterObj) == 0 && meterObj is IAudioMeterInformation meter)
                {
                    if (meter.GetPeakValue(out float pv) == 0)
                        peak = Math.Round(Math.Clamp(pv, 0f, 1f), 3);
                    ReleaseCom(meterObj);
                }
            }
        }
        catch
        {
        }
        finally
        {
            ReleaseCom(mic);
        }

        EnumerateDevices(enumerator, EDataFlow_Capture, defaultId, AudioEndpointDirection.Capture, inputs);
        return (hasMic, vol, muted, inputs, peak);
    }

    private static void EnumerateDevices(
        IMMDeviceEnumerator enumerator,
        int dataFlow,
        string defaultId,
        AudioEndpointDirection dir,
        List<AudioEndpointInfo> list)
    {
        IMMDeviceCollection? collection = null;
        try
        {
            if (enumerator.EnumAudioEndpoints(dataFlow, DEVICE_STATE_ACTIVE, out collection) != 0 || collection is null)
                return;

            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? dev = null;
                IPropertyStore? store = null;
                try
                {
                    if (collection.Item(i, out dev) != 0 || dev is null) continue;
                    dev.GetId(out var id);
                    string name = id;
                    if (dev.OpenPropertyStore(STGM_READ, out store) == 0 && store is not null)
                    {
                        var key = PKeyDeviceFriendlyName;
                        if (store.GetValue(ref key, out var pv) == 0)
                        {
                            name = pv.GetStringValue() ?? id;
                            PropVariantClear(ref pv);
                        }
                    }
                    list.Add(new AudioEndpointInfo(id, name, dir, string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase), true));
                }
                finally
                {
                    ReleaseCom(store);
                    ReleaseCom(dev);
                }
            }
        }
        catch
        {
        }
        finally
        {
            ReleaseCom(collection);
        }
    }

    private static void ReadSessionsFromDevice(IMMDevice device, List<AppAudioSessionInfo> output)
    {
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? enumSessions = null;
        try
        {
            var iid = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj is not IAudioSessionManager2 sessionMgr)
                return;

            mgr = sessionMgr;
            if (mgr.GetSessionEnumerator(out enumSessions) != 0 || enumSessions is null)
                return;

            enumSessions.GetCount(out int count);
            for (int i = 0; i < Math.Min(count, 24); i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumSessions.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    if (ctrl is not IAudioSessionControl2 ctrl2) continue;

                    ctrl2.GetProcessId(out uint pid);
                    ctrl2.GetSessionInstanceIdentifier(out string? sessionIdent);
                    ctrl2.GetDisplayName(out string? dispName);
                    string label = CleanSessionName(dispName, (int)pid);
                    if (string.IsNullOrWhiteSpace(label) || string.IsNullOrWhiteSpace(sessionIdent))
                        continue;

                    int volPct = 100;
                    bool muted = false;
                    if (ctrl is ISimpleAudioVolume simple)
                    {
                        if (simple.GetMasterVolume(out float scalar) == 0)
                            volPct = (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100.0);
                        simple.GetMute(out muted);
                    }

                    output.Add(new AppAudioSessionInfo((int)pid, sessionIdent, label, volPct, muted));
                }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }
        }
        catch
        {
        }
        finally
        {
            ReleaseCom(enumSessions);
            ReleaseCom(mgr);
        }
    }

    // Some apps only give their internal name: "AacAmbientLighting", "Microsoft Edge WebView2"
    internal static string FriendlyName(string name)
    {
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];
        if (name.Contains("WebView2", StringComparison.OrdinalIgnoreCase))
            return "Web content (Edge)";
        if (name.Equals("AacAmbientLighting", StringComparison.OrdinalIgnoreCase))
            return "Ambient Lighting";
        // Three or more words run together get spaces; names like OneDrive or WhatsApp stay as they are
        if (!name.Contains(' ') && System.Text.RegularExpressions.Regex.IsMatch(name, "^(?:[A-Z][a-z]+){3,}$"))
            return System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
        return name;
    }

    private static string CleanSessionName(string? rawName, int pid)
    {
        if (!string.IsNullOrWhiteSpace(rawName) && !rawName.StartsWith("@", StringComparison.Ordinal))
            return FriendlyName(rawName.Trim());
        if (pid <= 0) return "System Sounds";
        try
        {
            using var p = Process.GetProcessById(pid);
            try
            {
                var description = p.MainModule?.FileVersionInfo.FileDescription;
                if (!string.IsNullOrWhiteSpace(description)) return FriendlyName(description.Trim());
            }
            catch
            {
                // Protected processes don't expose their file details.
            }
            return FriendlyName(p.ProcessName);
        }
        catch
        {
            // The app behind this stream has already closed, so there is nothing to control
            return string.Empty;
        }
    }

    private static bool WithDefaultEndpointVolume(int dataFlow, Func<IAudioEndpointVolume, bool> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? dev = null;
        IAudioEndpointVolume? epv = null;
        try
        {
            enumerator = CreateEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(dataFlow, dataFlow == EDataFlow_Capture ? ERole_Communications : ERole_Multimedia, out dev) != 0 || dev is null)
                return false;

            var iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var volObj) != 0 || volObj is not IAudioEndpointVolume endpointVol)
                return false;

            epv = endpointVol;
            return action(epv);
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(epv);
            ReleaseCom(dev);
            ReleaseCom(enumerator);
        }
    }

    private static bool WithAppSessionVolume(string sessionIdentifier, Func<ISimpleAudioVolume, bool> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? dev = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? enumSessions = null;
        try
        {
            enumerator = CreateEnumerator();
            if (enumerator.GetDefaultAudioEndpoint(EDataFlow_Render, ERole_Multimedia, out dev) != 0 || dev is null)
                return false;

            var iid = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
            if (dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var obj) != 0 || obj is not IAudioSessionManager2 sessionMgr)
                return false;

            mgr = sessionMgr;
            if (mgr.GetSessionEnumerator(out enumSessions) != 0 || enumSessions is null)
                return false;

            enumSessions.GetCount(out int count);
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctrl = null;
                try
                {
                    if (enumSessions.GetSession(i, out ctrl) != 0 || ctrl is null) continue;
                    if (ctrl is IAudioSessionControl2 c2 &&
                        c2.GetSessionInstanceIdentifier(out var ident) == 0 &&
                        string.Equals(ident, sessionIdentifier, StringComparison.OrdinalIgnoreCase) &&
                        ctrl is ISimpleAudioVolume simple)
                    {
                        return action(simple);
                    }
                }
                finally
                {
                    ReleaseCom(ctrl);
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            ReleaseCom(enumSessions);
            ReleaseCom(mgr);
            ReleaseCom(dev);
            ReleaseCom(enumerator);
        }
    }

    private static void TryReadVolume(IMMDevice device, out int percent, out bool muted)
    {
        percent = 0;
        muted = false;
        IAudioEndpointVolume? epv = null;
        try
        {
            var iid = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");
            if (device.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out var volObj) == 0 && volObj is IAudioEndpointVolume vol)
            {
                epv = vol;
                if (epv.GetMasterVolumeLevelScalar(out float scalar) == 0)
                    percent = (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100.0);
                epv.GetMute(out muted);
            }
        }
        finally
        {
            ReleaseCom(epv);
        }
    }

    private static IMMDeviceEnumerator CreateEnumerator()
    {
        var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))
            ?? throw new InvalidOperationException("MMDeviceEnumerator COM class unavailable.");
        return (IMMDeviceEnumerator)Activator.CreateInstance(type)!;
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
            Marshal.ReleaseComObject(obj);
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey
    {
        public Guid fmtid;
        public uint pid;
        public PropertyKey(Guid f, uint p) { fmtid = f; pid = p; }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pointerValue;
        public string? GetStringValue() => vt == 31 && pointerValue != IntPtr.Zero ? Marshal.PtrToStringUni(pointerValue) : null;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        int GetCount(out uint numDevices);
        int Item(uint deviceIndex, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        int OpenPropertyStore(int access, out IPropertyStore properties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint propCount);
        int GetAt(uint prop, out PropertyKey key);
        int GetValue(ref PropertyKey key, out PropVariant value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr notify);
        int UnregisterControlChangeNotify(IntPtr notify);
        int GetChannelCount(out uint channelCount);
        int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        int GetMasterVolumeLevel(out float levelDb);
        int GetMasterVolumeLevelScalar(out float level);
        int SetChannelVolumeLevel(uint channelNumber, float levelDb, ref Guid eventContext);
        int SetChannelVolumeLevelScalar(uint channelNumber, float level, ref Guid eventContext);
        int GetChannelVolumeLevel(uint channelNumber, out float levelDb);
        int GetChannelVolumeLevelScalar(uint channelNumber, out float level);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool isMuted, ref Guid eventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool isMuted);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        int GetPeakValue(out float peak);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int GetAudioSessionControl(IntPtr audioSessionGuid, uint streamFlags, out IAudioSessionControl sessionControl);
        int GetSimpleAudioVolume(IntPtr audioSessionGuid, uint streamFlags, out ISimpleAudioVolume audioVolume);
        int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        int GetCount(out int sessionCount);
        int GetSession(int sessionIndex, out IAudioSessionControl session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        int GetState(out int state);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string displayName);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string value);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetGroupingParam(out Guid groupingParam);
        int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        int RegisterAudioSessionNotification(IntPtr client);
        int UnregisterAudioSessionNotification(IntPtr client);
    }

    [ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int GetState(out int state);
        int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string displayName);
        int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string value);
        int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string value, ref Guid eventContext);
        int GetGroupingParam(out Guid groupingParam);
        int SetGroupingParam(ref Guid @override, ref Guid eventContext);
        int RegisterAudioSessionNotification(IntPtr client);
        int UnregisterAudioSessionNotification(IntPtr client);
        int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string value);
        int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string value);
        int GetProcessId(out uint processId);
        int IsSystemSoundsSession();
        int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        int SetMasterVolume(float level, ref Guid eventContext);
        int GetMasterVolume(out float level);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool isMuted, ref Guid eventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool isMuted);
    }

    [ComImport, Guid("f8679f50-850a-41cf-9c72-430f290290c8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfigClient
    {
        int GetMixFormat(string deviceName, IntPtr format);
        int GetDeviceFormat(string deviceName, bool def, IntPtr format);
        int ResetDeviceFormat(string deviceName);
        int SetDeviceFormat(string deviceName, IntPtr endpointFormat, IntPtr mixFormat);
        int GetProcessingPeriod(string deviceName, bool def, IntPtr defaultPeriod, IntPtr minPeriod);
        int SetProcessingPeriod(string deviceName, IntPtr period);
        int GetShareMode(string deviceName, IntPtr mode);
        int SetShareMode(string deviceName, IntPtr mode);
        int GetPropertyValue(string deviceName, int store, IntPtr key, IntPtr pv);
        int SetPropertyValue(string deviceName, int store, IntPtr key, IntPtr pv);
        int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceId, int role);
        int SetEndpointVisibility(string deviceId, bool visible);
    }
}
