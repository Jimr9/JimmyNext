using System;
using NAudio.CoreAudioApi;

namespace WSJTX_Controller
{
    // Wraps Windows' Core Audio ENDPOINT (device) master volume (IAudioEndpointVolume, via
    // NAudio's MMDevice.AudioEndpointVolume) -- the SAME master level shown in Windows Sound
    // settings for the device itself, affecting every application that uses it. Distinct from
    // ProcessAudioSessionVolume.cs's per-application Volume Mixer session control, which scales
    // only jimmy-engine-host.exe's own session. See OptionsDlg.cs's "Radio input/output master
    // level percent" controls (Options > Decode Engine) and Controller.
    // ApplyRadioMasterAudioLevels for the only callers.
    public static class AudioEndpointMasterVolume
    {
        // 0.0-1.0, or null if the device can't be resolved. isRender: true = output/speakers
        // (DataFlow.Render), false = input/microphone (DataFlow.Capture). deviceName matches the
        // same FriendlyName string NativeEngineClient's own device-name CLI args use; empty/null
        // = system default. Never throws: a USB sound device still waking up can refuse the level
        // itself, not only the search for it (0x800703E3 at startup, 2026-12-28, which stopped the
        // engine from launching). log, when given, gets one line saying why.
        public static float? GetVolume(string deviceName, bool isRender, Action<string> log = null)
        {
            try
            {
                using (var device = FindDevice(deviceName, isRender))
                {
                    float? level = device?.AudioEndpointVolume?.MasterVolumeLevelScalar;
                    if (level == null) log?.Invoke($"{Describe(deviceName, isRender)} level not read: device not available");
                    return level;
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"{Describe(deviceName, isRender)} level not read: {ex.Message}");
                return null;
            }
        }

        public static bool SetVolume(string deviceName, bool isRender, float volume, Action<string> log = null)
        {
            try
            {
                using (var device = FindDevice(deviceName, isRender))
                {
                    if (device?.AudioEndpointVolume == null)
                    {
                        log?.Invoke($"{Describe(deviceName, isRender)} level not set: device not available");
                        return false;
                    }
                    device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Max(0.0f, Math.Min(1.0f, volume));
                    return true;
                }
            }
            catch (Exception ex)
            {
                log?.Invoke($"{Describe(deviceName, isRender)} level not set: {ex.Message}");
                return false;
            }
        }

        private static string Describe(string deviceName, bool isRender) =>
            $"Windows {(isRender ? "output" : "input")} '{deviceName}'";

        // The default device only when no device is named. A named device that is missing (radio
        // off) is "not available": the default is the operator's own speakers or microphone, and
        // the radio's level must never be put on those.
        private static MMDevice FindDevice(string deviceName, bool isRender)
        {
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    DataFlow flow = isRender ? DataFlow.Render : DataFlow.Capture;
                    MMDevice device = null;

                    if (!string.IsNullOrWhiteSpace(deviceName))
                    {
                        foreach (var d in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
                        {
                            if (d.FriendlyName == deviceName) { device = d; break; }
                            d.Dispose();
                        }
                    }
                    else
                        device = enumerator.GetDefaultAudioEndpoint(flow, Role.Console);
                    return device;
                }
            }
            catch
            {
                // Best-effort: a device disappearing mid-call, or any other Core Audio COM
                // hiccup, should read back as "not available", never throw into the UI.
                return null;
            }
        }
    }
}
