using System;
using System.Collections;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using HarmonyLib;
using UnityEngine;

namespace LivCameraLinuxFix
{
    internal static class LivPatches
    {
        private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        private const BindingFlags AnyStatic   = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;

        private static Harmony _harmony;
        private static MethodInfo _deleteMatchingFilesAsync;

        // Cached reflection handles for LckNativeRecordingService & LckEncoder (zero compile-time LIV dependency)
        private static FieldInfo _fMuxOut, _fMuxW, _fMuxH, _fMuxFps, _fMuxVbr, _fMuxAbr, _fMuxSr, _fMuxCh;
        private static ConstructorInfo _ctorPacketCallback;
        private static MethodInfo _mLckResultSuccess, _mEventBusTrigger;
        private static Type _tEncoderStartedEvent, _tEncoderStoppedEvent, _tSessionData;
        private static FieldInfo _fEncActive, _fEncCtx, _fEncHandlers, _fEncConsumers, _fEncConsumerMap;
        private static FieldInfo _fEncOutCfg, _fEncTexProv, _fEncBus, _fEncCh, _fEncSr, _fEncSession;
        private static PropertyInfo _pCameraTrackTex, _pAudioBuf, _pAudioCount, _pSessFrames, _pSessAudio, _pSessTime;

        private static bool _muxerCreated;
        private static bool _linuxEncoderActive;

        public static void Apply()
        {
            _harmony = new Harmony(Plugin.PluginGuid);
            PatchGallery();
            if (Plugin.FixVideoRecording.Value) PatchRecorder();
        }

        public static void Remove()
        {
            _harmony?.UnpatchSelf();
            _harmony = null;
        }

        private static Type FindLckType(string fullName) =>
            Type.GetType(fullName + ", LIV.LCK", false) ?? AccessTools.TypeByName(fullName);

        private static void PatchGallery()
        {
            Type fileUtil = FindLckType("Liv.Lck.Utilities.FileUtility");
            MethodInfo copy = fileUtil?.GetMethod("CopyToGallery", AnyStatic, null, new[] { typeof(string), typeof(string), typeof(Action<bool, string>) }, null);
            if (copy == null) { Plugin.Log.LogError("Could not find FileUtility.CopyToGallery."); return; }

            _deleteMatchingFilesAsync = fileUtil.GetMethod("DeleteMatchingFilesAsync", AnyStatic, null, new[] { typeof(string) }, null);
            _harmony.Patch(copy, prefix: new HarmonyMethod(typeof(LivPatches), nameof(CopyToGalleryPrefix)));
            Plugin.Log.LogInfo("Patched FileUtility.CopyToGallery.");
        }

        private static void PatchRecorder()
        {
            Type svc = FindLckType("Liv.Lck.Recorder.LckNativeRecordingService");
            Type enc = FindLckType("Liv.Lck.Encoding.LckEncoder");
            Type muxCfg = FindLckType("Liv.Lck.Recorder.MuxerConfig");
            Type cbType = FindLckType("Liv.Lck.Encoding.LckEncodedPacketCallback");
            Type resType = FindLckType("Liv.Lck.LckResult");
            Type audioBufType = FindLckType("Liv.Lck.Collections.AudioBuffer");
            _tEncoderStartedEvent = FindLckType("Liv.Lck.LckEvents+EncoderStartedEvent");
            _tEncoderStoppedEvent = FindLckType("Liv.Lck.LckEvents+EncoderStoppedEvent");
            _tSessionData = FindLckType("Liv.Lck.Encoding.EncoderSessionData");

            if (svc == null || enc == null || muxCfg == null || cbType == null || resType == null || audioBufType == null
                || _tEncoderStartedEvent == null || _tEncoderStoppedEvent == null || _tSessionData == null)
            {
                Plugin.Log.LogWarning("LIV recorder types not found — skipping Linux video recorder patch.");
                return;
            }

            _fMuxOut = muxCfg.GetField("outputPath"); _fMuxW = muxCfg.GetField("width"); _fMuxH = muxCfg.GetField("height");
            _fMuxFps = muxCfg.GetField("framerate");  _fMuxVbr = muxCfg.GetField("videoBitrate"); _fMuxAbr = muxCfg.GetField("audioBitrate");
            _fMuxSr  = muxCfg.GetField("samplerate"); _fMuxCh = muxCfg.GetField("channels");
            _ctorPacketCallback = cbType.GetConstructor(new[] { typeof(IntPtr), typeof(IntPtr) });
            _mLckResultSuccess = resType.GetMethod("NewSuccess", AnyStatic, null, Type.EmptyTypes, null);

            _fEncActive      = enc.GetField("_isActive", AnyInstance);
            _fEncCtx         = enc.GetField("_encoderContext", AnyInstance);
            _fEncHandlers    = enc.GetField("_registeredPacketHandlers", AnyInstance);
            _fEncConsumers   = enc.GetField("_activeConsumers", AnyInstance);
            _fEncConsumerMap = enc.GetField("_consumerHandlers", AnyInstance);
            _fEncOutCfg      = enc.GetField("_outputConfigurer", AnyInstance);
            _fEncTexProv     = enc.GetField("_videoTextureProvider", AnyInstance);
            _fEncBus         = enc.GetField("_eventBus", AnyInstance);
            _fEncCh          = enc.GetField("_numberOfAudioChannels", AnyInstance);
            _fEncSr          = enc.GetField("_audioSampleRate", AnyInstance);
            _fEncSession     = enc.GetField("_currentEncoderSessionData", AnyInstance);

            _pAudioBuf   = audioBufType.GetProperty("Buffer", AnyInstance);
            _pAudioCount = audioBufType.GetProperty("Count", AnyInstance);
            _pSessFrames = _tSessionData.GetProperty("EncodedVideoFrames", AnyInstance);
            _pSessAudio  = _tSessionData.GetProperty("EncodedAudioSamplesPerChannel", AnyInstance);
            _pSessTime   = _tSessionData.GetProperty("CaptureTimeSeconds", AnyInstance);

            void Patch(Type t, string m, string prefix) =>
                _harmony.Patch(t.GetMethod(m, AnyInstance), prefix: new HarmonyMethod(typeof(LivPatches), prefix));

            Patch(svc, "CreateNativeMuxer",    nameof(CreateMuxerPrefix));
            Patch(svc, "HasNativeMuxer",       nameof(HasMuxerPrefix));
            Patch(svc, "StartNativeMuxer",     nameof(StartMuxerPrefix));
            Patch(svc, "StopNativeMuxer",      nameof(StopMuxerPrefix));
            Patch(svc, "DestroyNativeMuxer",   nameof(DestroyMuxerPrefix));
            Patch(svc, "GetMuxPacketCallback", nameof(GetMuxCallbackPrefix));

            Patch(enc, "StartEncoderInternal",       nameof(StartEncoderPrefix));
            Patch(enc, "ProvideDataToEncoder",       nameof(ProvideDataPrefix));
            Patch(enc, "StopNativeEncoder",          nameof(StopEncoderPrefix));
            Patch(enc, "FinalizeEncoderStop",        nameof(FinalizeEncoderPrefix));
            Patch(enc, "AddEncodedPacketHandler",    nameof(AddHandlerPrefix));
            Patch(enc, "RemoveEncodedPacketHandler", nameof(RemoveHandlerPrefix));

            Plugin.Log.LogInfo("Patched LIV recorder & encoder for Linux.");
        }

        // --- Gallery redirect ---

        private static bool CopyToGalleryPrefix(string sourceFilePath, string albumName, Action<bool, string> callback, ref Task __result)
        {
            if (!Plugin.Enabled.Value || Application.platform == RuntimePlatform.Android || !WinePaths.IsLinuxHost)
                return true;

            bool isVideo = !string.IsNullOrEmpty(sourceFilePath)
                && Path.GetExtension(sourceFilePath).Equals(".mp4", StringComparison.OrdinalIgnoreCase);

            if ((isVideo && !Plugin.FixVideosDirectory.Value) || (!isVideo && !Plugin.FixPicturesDirectory.Value))
                return true;

            if (FlatpakSupport.IsBlocked(isVideo))
            {
                Plugin.Log.LogWarning($"Flatpak Steam lacks {(isVideo ? "Videos" : "Pictures")} permission; using Proton folder. Fix: {FlatpakSupport.OverrideCommand}");
                FlatpakSupport.NotifyBlocked(isVideo);
                return true;
            }

            string targetDos = WinePaths.ResolveGalleryBase(isVideo, out string targetUnix);
            if (string.IsNullOrEmpty(targetDos)) return true;

            __result = CopyToLinuxGalleryAsync(sourceFilePath, albumName, callback, isVideo, targetDos, targetUnix);
            return false;
        }

        private static async Task CopyToLinuxGalleryAsync(string src, string album, Action<bool, string> cb, bool isVideo, string baseDos, string baseUnix)
        {
            if (string.IsNullOrEmpty(src) || !File.Exists(src)) { cb?.Invoke(false, src); return; }

            try
            {
                string file = Path.GetFileName(src);
                bool useAlbum = Plugin.UseAlbumSubfolder.Value && !string.IsNullOrWhiteSpace(album);
                string dir = useAlbum ? Path.Combine(baseDos, album) : baseDos;
                string dst = Path.Combine(dir, file);
                bool fallback = false;

                try
                {
                    if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                    if (!SamePath(src, dst)) await Task.Run(() => File.Copy(src, dst, true));
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogWarning($"Failed writing to '{dir}' ({ex.Message}); falling back to Proton folder.");
                    if (FlatpakSupport.IsFlatpakSteam) FlatpakSupport.NotifyBlocked(isVideo);
                    string fbRoot = Environment.GetFolderPath(isVideo ? Environment.SpecialFolder.MyVideos : Environment.SpecialFolder.MyPictures);
                    string fbDir = !string.IsNullOrWhiteSpace(album) ? Path.Combine(fbRoot, album) : fbRoot;
                    if (!Directory.Exists(fbDir)) Directory.CreateDirectory(fbDir);
                    dst = Path.Combine(fbDir, file);
                    if (!SamePath(src, dst)) await Task.Run(() => File.Copy(src, dst, true));
                    fallback = true;
                }

                if (!SamePath(src, dst))
                {
                    try
                    {
                        if (_deleteMatchingFilesAsync?.Invoke(null, new object[] { src }) is Task t) await t;
                        else await Task.Run(() => { if (File.Exists(src)) File.Delete(src); });
                    }
                    catch { }
                }

                if (!fallback)
                {
                    string shown = !string.IsNullOrEmpty(baseUnix) ? (useAlbum ? $"{baseUnix}/{album}/{file}" : $"{baseUnix}/{file}") : dst;
                    Plugin.Log.LogInfo($"Saved LIV {(isVideo ? "video" : "photo")} -> {shown}");
                }
                cb?.Invoke(true, dst);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"Error saving LIV {(isVideo ? "video" : "photo")}: {ex.Message}");
                cb?.Invoke(false, src);
            }
        }

        private static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        }

        // --- Bundled Linux recorder hooks ---

        private static bool UseLinuxRecorder => Plugin.Enabled.Value && Plugin.FixVideoRecording.Value && WinePaths.IsLinuxHost;

        private static bool CreateMuxerPrefix(ref bool __result)
        {
            if (!UseLinuxRecorder) return true;
            _muxerCreated = LinuxRecorder.EnsureNativeLoaded();
            __result = _muxerCreated;
            return false;
        }

        private static bool HasMuxerPrefix(ref bool __result)
        {
            if (!UseLinuxRecorder) return true;
            __result = _muxerCreated;
            return false;
        }

        private static bool StartMuxerPrefix(object config, ref bool __result)
        {
            if (!UseLinuxRecorder) return true;
            string outPath = (string)_fMuxOut.GetValue(config);
            int w   = Convert.ToInt32(_fMuxW.GetValue(config));
            int h   = Convert.ToInt32(_fMuxH.GetValue(config));
            int fps = Convert.ToInt32(_fMuxFps.GetValue(config));
            int vbr = Convert.ToInt32(_fMuxVbr.GetValue(config));
            int abr = Convert.ToInt32(_fMuxAbr.GetValue(config));
            int sr  = Convert.ToInt32(_fMuxSr.GetValue(config));
            int ch  = Convert.ToInt32(_fMuxCh.GetValue(config));

            __result = LinuxRecorder.StartSession(outPath, w, h, fps, vbr, sr, ch, abr);
            return false;
        }

        private static bool StopMuxerPrefix(ref bool __result)
        {
            if (!UseLinuxRecorder) return true;
            __result = LinuxRecorder.StopAndFinalize();
            return false;
        }

        private static bool DestroyMuxerPrefix()
        {
            if (!UseLinuxRecorder) return true;
            LinuxRecorder.DestroySession();
            _muxerCreated = false;
            return false;
        }

        private static bool GetMuxCallbackPrefix(ref object __result)
        {
            if (!UseLinuxRecorder) return true;
            __result = _ctorPacketCallback.Invoke(new object[] { new IntPtr(1), new IntPtr(1) });
            return false;
        }

        private static bool StartEncoderPrefix(object __instance, object initialHandlers, ref object __result)
        {
            if (!UseLinuxRecorder || !LinuxRecorder.HasActiveSession) return true;

            if (initialHandlers is IEnumerable list && _fEncHandlers.GetValue(__instance) is IList reg)
                foreach (object h in list) if (!reg.Contains(h)) reg.Add(h);

            object cfg = _fEncOutCfg.GetValue(__instance);
            uint ch = ReadLckResultUInt(cfg, "GetNumberOfAudioChannels", 2);
            uint sr = ReadLckResultUInt(cfg, "GetAudioSampleRate", 48000);

            _fEncCh.SetValue(__instance, ch);
            _fEncSr.SetValue(__instance, sr);
            _fEncCtx.SetValue(__instance, new IntPtr(1));
            _fEncActive.SetValue(__instance, true);
            _fEncSession.SetValue(__instance, Activator.CreateInstance(_tSessionData));
            _linuxEncoderActive = true;

            object ok = _mLckResultSuccess.Invoke(null, null);
            TriggerBusEvent(_fEncBus.GetValue(__instance), _tEncoderStartedEvent, ok);
            __result = ok;
            return false;
        }

        private static bool ProvideDataPrefix(object __instance, float videoTime, object audioData, bool encodeVideo)
        {
            if (!_linuxEncoderActive) return true;
            if (!LinuxRecorder.HasActiveSession) return false;

            object sess = _fEncSession.GetValue(__instance);
            uint ch = Math.Max(1u, (uint)_fEncCh.GetValue(__instance));

            if (audioData != null)
            {
                int count = (int)_pAudioCount.GetValue(audioData);
                if (count > 0)
                {
                    float[] buf = (float[])_pAudioBuf.GetValue(audioData);
                    LinuxRecorder.SubmitAudio(buf, count);
                    ulong prev = (ulong)_pSessAudio.GetValue(sess);
                    _pSessAudio.SetValue(sess, prev + (ulong)(count / ch));
                }
            }

            if (encodeVideo)
            {
                object texProv = _fEncTexProv.GetValue(__instance);
                if (texProv != null)
                {
                    if (_pCameraTrackTex == null) _pCameraTrackTex = texProv.GetType().GetProperty("CameraTrackTexture", AnyInstance);
                    var rt = _pCameraTrackTex?.GetValue(texProv) as RenderTexture;
                    if (rt != null)
                    {
                        ulong ptsUs = (ulong)(Math.Max(0f, videoTime) * 1000000.0);
                        LinuxRecorder.SubmitVideoFrame(rt, ptsUs);
                        _pSessFrames.SetValue(sess, (ulong)_pSessFrames.GetValue(sess) + 1UL);
                        _pSessTime.SetValue(sess, videoTime);
                    }
                }
            }

            _fEncSession.SetValue(__instance, sess);
            return false;
        }

        private static bool StopEncoderPrefix(object __instance, ref object __result)
        {
            if (!_linuxEncoderActive) return true;
            LinuxRecorder.BeginStopping();
            _fEncActive.SetValue(__instance, false);
            __result = _mLckResultSuccess.Invoke(null, null);
            return false;
        }

        private static bool FinalizeEncoderPrefix(object __instance, ref object __result)
        {
            if (!_linuxEncoderActive) return true;
            _linuxEncoderActive = false;

            (_fEncHandlers.GetValue(__instance) as IList)?.Clear();
            var consumers = _fEncConsumers.GetValue(__instance);
            consumers?.GetType().GetMethod("Clear")?.Invoke(consumers, null);
            (_fEncConsumerMap.GetValue(__instance) as IDictionary)?.Clear();
            _fEncCtx.SetValue(__instance, IntPtr.Zero);

            object ok = _mLckResultSuccess.Invoke(null, null);
            TriggerBusEvent(_fEncBus.GetValue(__instance), _tEncoderStoppedEvent, ok);
            __result = ok;
            return false;
        }

        private static bool AddHandlerPrefix(object __instance, object handler)
        {
            if (!_linuxEncoderActive && !LinuxRecorder.HasActiveSession) return true;
            if (_fEncHandlers.GetValue(__instance) is IList reg && !reg.Contains(handler)) reg.Add(handler);
            return false;
        }

        private static bool RemoveHandlerPrefix(object __instance, object handler)
        {
            if (!_linuxEncoderActive && !LinuxRecorder.HasActiveSession) return true;
            (_fEncHandlers.GetValue(__instance) as IList)?.Remove(handler);
            return false;
        }

        private static uint ReadLckResultUInt(object cfg, string method, uint fallback)
        {
            try
            {
                object res = cfg?.GetType().GetMethod(method, AnyInstance)?.Invoke(cfg, null);
                object val = res?.GetType().GetProperty("Result", AnyInstance)?.GetValue(res);
                return val != null ? Convert.ToUInt32(val) : fallback;
            }
            catch { return fallback; }
        }

        private static void TriggerBusEvent(object bus, Type eventType, object lckResult)
        {
            if (bus == null || eventType == null) return;
            if (_mEventBusTrigger == null) _mEventBusTrigger = bus.GetType().GetMethod("Trigger", AnyInstance);
            object evt = Activator.CreateInstance(eventType, lckResult);
            _mEventBusTrigger?.MakeGenericMethod(eventType).Invoke(bus, new[] { evt });
        }
    }
}
