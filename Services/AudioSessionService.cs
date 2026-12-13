using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WinIslandNative.Services;

/// <summary>
/// Native Windows Core Audio (WASAPI) per-app volume controller.
/// Adjusts ONLY the active media player's audio session volume (±5%) without changing Windows master volume.
/// </summary>
public static class AudioSessionService
{
    public static (float volume, bool muted, bool found) AdjustAppVolume(string sourceAppId, float delta)
    {
        string? targetProc = ResolveProcessName(sourceAppId);
        if (string.IsNullOrWhiteSpace(targetProc)) return (0, false, false);

        return WithMatchingSession(targetProc, simpleVol =>
        {
            simpleVol.GetMasterVolume(out float current);
            simpleVol.GetMute(out bool muted);
            float next = Math.Clamp(current + delta, 0f, 1f);
            Guid ctx = Guid.Empty;
            simpleVol.SetMasterVolume(next, ref ctx);
            if (muted && delta > 0)
            {
                simpleVol.SetMute(false, ref ctx);
                muted = false;
            }
            return (next, muted, true);
        });
    }

    public static (float volume, bool muted, bool found) ToggleAppMute(string sourceAppId)
    {
        string? targetProc = ResolveProcessName(sourceAppId);
        if (string.IsNullOrWhiteSpace(targetProc)) return (0, false, false);

        return WithMatchingSession(targetProc, simpleVol =>
        {
            simpleVol.GetMasterVolume(out float current);
            simpleVol.GetMute(out bool muted);
            bool nextMute = !muted;
            Guid ctx = Guid.Empty;
            simpleVol.SetMute(nextMute, ref ctx);
            return (current, nextMute, true);
        });
    }

    private static string? ResolveProcessName(string sourceAppId)
    {
        if (string.IsNullOrWhiteSpace(sourceAppId)) return null;
        string lower = sourceAppId.ToLowerInvariant();
        if (lower.Contains("spotify")) return "spotify";
        if (lower.Contains("chrome")) return "chrome";
        if (lower.Contains("msedge") || lower.Contains("edge")) return "msedge";
        if (lower.Contains("firefox")) return "firefox";
        if (lower.Contains("brave")) return "brave";
        if (lower.Contains("opera")) return "opera";
        if (lower.Contains("vivaldi")) return "vivaldi";
        if (lower.Contains("vlc")) return "vlc";
        if (lower.Contains("applemusic")) return "applemusic";
        if (lower.EndsWith(".exe")) return Path.GetFileNameWithoutExtension(lower);
        return null;
    }

    private static (float volume, bool muted, bool found) WithMatchingSession(
        string targetProcName,
        Func<ISimpleAudioVolume, (float, bool, bool)> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? mgr = null;
        IAudioSessionEnumerator? sessionEnum = null;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            enumerator.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out device);

            Guid iid = typeof(IAudioSessionManager2).GUID;
            device.Activate(ref iid, 0, IntPtr.Zero, out object o);
            mgr = (IAudioSessionManager2)o;
            mgr.GetSessionEnumerator(out sessionEnum);
            sessionEnum.GetCount(out int count);

            (float vol, bool muted, bool found) result = (0, false, false);

            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl? ctl = null;
                try
                {
                    sessionEnum.GetSession(i, out ctl);
                    if (ctl is IAudioSessionControl2 ctl2)
                    {
                        ctl2.GetProcessId(out uint pid);
                        if (pid == 0) continue;

                        string? procName = null;
                        try
                        {
                            using var p = Process.GetProcessById((int)pid);
                            procName = p.ProcessName.ToLowerInvariant();
                        }
                        catch { continue; }

                        if (procName == targetProcName && ctl is ISimpleAudioVolume simpleVol)
                        {
                            result = action(simpleVol);
                            // Apply to all matching tabs/processes (e.g. multi-process browsers)
                        }
                    }
                }
                finally
                {
                    if (ctl != null) Marshal.ReleaseComObject(ctl);
                }
            }

            return result;
        }
        catch
        {
            return (0, false, false);
        }
        finally
        {
            if (sessionEnum != null) Marshal.ReleaseComObject(sessionEnum);
            if (mgr != null) Marshal.ReleaseComObject(mgr);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    // Core Audio COM Interop
    private enum EDataFlow { eRender = 0, eCapture = 1, eAll = 2 }
    private enum ERole { eConsole = 0, eMultimedia = 1, eCommunications = 2 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumerator { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImpl1();
        [PreserveSig] int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, out IMMDevice ppDevice);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        int NotImpl1();
        int NotImpl2();
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator SessionEnum);
    }

    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl Session);
    }

    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl { }

    [Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        int NotImpl1(); int NotImpl2(); int NotImpl3(); int NotImpl4();
        int NotImpl5(); int NotImpl6(); int NotImpl7(); int NotImpl8(); int NotImpl9();
        int NotImpl10(); int NotImpl11();
        [PreserveSig] int GetProcessId(out uint pRetVal);
    }

    [Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float fLevel, ref Guid EventContext);
        [PreserveSig] int GetMasterVolume(out float pfLevel);
        [PreserveSig] int SetMute(bool bMute, ref Guid EventContext);
        [PreserveSig] int GetMute(out bool pbMute);
    }
}
