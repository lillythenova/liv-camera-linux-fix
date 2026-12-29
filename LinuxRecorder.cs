using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace LivCameraLinuxFix
{
    internal static class LinuxRecorder
    {
        private const string EmbeddedResourceName = "LivCameraLinuxFix.Resources.liv_linux_encoder.dll.gz";

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibraryW(string path);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr mod, string name);

        [StructLayout(LayoutKind.Sequential)]
        private struct LivEncConfig
        {
            public IntPtr output_path;
            public int width, height, framerate, video_bitrate;
            public int audio_sample_rate, audio_channels, audio_bitrate;
        }

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr CreateFn(ref LivEncConfig cfg, byte[] errBuf, int errLen);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int WriteVideoFn(IntPtr ctx, byte[] rgba, int w, int h, int flipY, ulong ptsUs);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int WriteAudioFn(IntPtr ctx, float[] samples, int count);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int FinalizeFn(IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void DestroyFn(IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate IntPtr LastErrFn(IntPtr ctx);

        private static readonly object _loadLock = new object();
        private static bool _loadAttempted, _nativeReady;
        private static CreateFn _create;
        private static WriteVideoFn _writeVideo;
        private static WriteAudioFn _writeAudio;
        private static FinalizeFn _finalize;
        private static DestroyFn _destroy;
        private static LastErrFn _lastErr;

        private struct WorkItem
        {
            public bool IsVideo;
            public byte[] VideoRgba;
            public int Width, Height;
            public ulong PtsUs;
            public float[] AudioSamples;
            public int AudioCount;
        }

        private static readonly object _sessionLock = new object();
        private static IntPtr _ctx;
        private static string _outputPath;
        private static Queue<WorkItem> _queue;
        private static Stack<byte[]> _framePool;
        private static AutoResetEvent _signal;
        private static Thread _worker;
        private static volatile bool _stopping, _workerStop;
        private static int _inFlightReadbacks, _queuedVideoFrames;
        private static int _encodedFrames;
        private static long _encodedAudioFloats;

        public static bool HasActiveSession => _ctx != IntPtr.Zero && !_stopping;

        public static bool EnsureNativeLoaded()
        {
            lock (_loadLock)
            {
                if (_loadAttempted) return _nativeReady;
                _loadAttempted = true;
                try
                {
                    using (var res = Assembly.GetExecutingAssembly().GetManifestResourceStream(EmbeddedResourceName))
                    {
                        if (res == null)
                        {
                            Plugin.Log.LogWarning($"Embedded native encoder resource '{EmbeddedResourceName}' not found.");
                            return false;
                        }

                        byte[] gzBytes;
                        using (var ms = new MemoryStream()) { res.CopyTo(ms); gzBytes = ms.ToArray(); }

                        uint hash = 2166136261u;
                        for (int i = 0; i < gzBytes.Length; i++) hash = (hash ^ gzBytes[i]) * 16777619u;

                        string dir = Path.Combine(Path.GetTempPath(), "LivCameraLinuxFix");
                        Directory.CreateDirectory(dir);
                        string dllPath = Path.Combine(dir, $"liv_linux_encoder_{hash:x8}.dll");

                        if (!File.Exists(dllPath) || new FileInfo(dllPath).Length == 0)
                        {
                            string tmp = dllPath + ".tmp";
                            using (var gz = new GZipStream(new MemoryStream(gzBytes), CompressionMode.Decompress))
                            using (var outFs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                                gz.CopyTo(outFs);
                            try { if (File.Exists(dllPath)) File.Delete(dllPath); File.Move(tmp, dllPath); }
                            catch { if (!File.Exists(dllPath)) dllPath = tmp; }
                        }

                        IntPtr mod = LoadLibraryW(dllPath);
                        if (mod == IntPtr.Zero)
                        {
                            Plugin.Log.LogError($"LoadLibraryW failed for '{dllPath}' (Win32 error {Marshal.GetLastWin32Error()}).");
                            return false;
                        }

                        _create     = Bind<CreateFn>(mod, "liv_enc_create");
                        _writeVideo = Bind<WriteVideoFn>(mod, "liv_enc_write_video_rgba");
                        _writeAudio = Bind<WriteAudioFn>(mod, "liv_enc_write_audio_f32");
                        _finalize   = Bind<FinalizeFn>(mod, "liv_enc_finalize");
                        _destroy    = Bind<DestroyFn>(mod, "liv_enc_destroy");
                        _lastErr    = Bind<LastErrFn>(mod, "liv_enc_last_error");
                        _nativeReady = _create != null && _writeVideo != null && _writeAudio != null && _finalize != null && _destroy != null;
                        return _nativeReady;
                    }
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError($"Failed to initialize bundled native encoder: {ex}");
                    return false;
                }
            }
        }

        private static T Bind<T>(IntPtr mod, string name) where T : Delegate
        {
            IntPtr p = GetProcAddress(mod, name);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(p);
        }

        public static bool StartSession(string outputPath, int width, int height, int fps, int videoBitrate, int sampleRate, int channels, int audioBitrate)
        {
            if (!EnsureNativeLoaded()) return false;
            DestroySession();

            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);

            IntPtr pathPtr = Marshal.StringToHGlobalUni(outputPath);
            try
            {
                var cfg = new LivEncConfig
                {
                    output_path = pathPtr,
                    width = width,
                    height = height,
                    framerate = fps,
                    video_bitrate = videoBitrate,
                    audio_sample_rate = sampleRate,
                    audio_channels = channels,
                    audio_bitrate = audioBitrate
                };
                byte[] errBuf = new byte[256];
                IntPtr ctx = _create(ref cfg, errBuf, errBuf.Length);
                if (ctx == IntPtr.Zero)
                {
                    int len = Array.IndexOf(errBuf, (byte)0);
                    string err = Encoding.UTF8.GetString(errBuf, 0, len >= 0 ? len : errBuf.Length);
                    Plugin.Log.LogError($"Linux recorder failed to start: {err}");
                    return false;
                }

                lock (_sessionLock)
                {
                    _ctx = ctx;
                    _outputPath = outputPath;
                    _queue = new Queue<WorkItem>(32);
                    _framePool = new Stack<byte[]>(6);
                    _signal = new AutoResetEvent(false);
                    _stopping = false;
                    _workerStop = false;
                    _inFlightReadbacks = 0;
                    _queuedVideoFrames = 0;
                    _encodedFrames = 0;
                    _encodedAudioFloats = 0;
                    _worker = new Thread(WorkerLoop) { Name = "LivLinuxEncoder", IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal };
                    _worker.Start();
                }

                Plugin.Log.LogInfo($"Started bundled Linux MP4 recording ({width}x{height}@{fps}fps, {sampleRate}Hz {channels}ch) -> {Path.GetFileName(outputPath)}");
                return true;
            }
            finally { Marshal.FreeHGlobal(pathPtr); }
        }

        public static void SubmitVideoFrame(RenderTexture rt, ulong ptsUs)
        {
            if (_ctx == IntPtr.Zero || _stopping || rt == null) return;
            if (Volatile.Read(ref _inFlightReadbacks) >= 3 || Volatile.Read(ref _queuedVideoFrames) >= 16) return;

            int w = rt.width, h = rt.height;
            if (w <= 0 || h <= 0) return;

            Interlocked.Increment(ref _inFlightReadbacks);
            try
            {
                AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, req =>
                {
                    try
                    {
                        if (req.hasError || _ctx == IntPtr.Zero || _workerStop) return;
                        NativeArray<byte> data = req.GetData<byte>();
                        int need = w * h * 4;
                        if (data.Length < need) return;

                        byte[] buf = RentBuffer(data.Length);
                        data.CopyTo(buf);

                        lock (_sessionLock)
                        {
                            if (_queue == null || _workerStop) { ReturnBuffer(buf); return; }
                            _queue.Enqueue(new WorkItem { IsVideo = true, VideoRgba = buf, Width = w, Height = h, PtsUs = ptsUs });
                            Interlocked.Increment(ref _queuedVideoFrames);
                            _signal?.Set();
                        }
                    }
                    catch { }
                    finally { Interlocked.Decrement(ref _inFlightReadbacks); }
                });
            }
            catch
            {
                Interlocked.Decrement(ref _inFlightReadbacks);
            }
        }

        public static void SubmitAudio(float[] samples, int count)
        {
            if (_ctx == IntPtr.Zero || _stopping || samples == null || count <= 0) return;
            float[] copy = new float[count];
            Buffer.BlockCopy(samples, 0, copy, 0, count * sizeof(float));

            lock (_sessionLock)
            {
                if (_queue == null || _workerStop) return;
                _queue.Enqueue(new WorkItem { IsVideo = false, AudioSamples = copy, AudioCount = count });
                _signal?.Set();
            }
        }

        public static void BeginStopping() => _stopping = true;

        public static bool StopAndFinalize()
        {
            if (_ctx == IntPtr.Zero) return false;
            _stopping = true;

            // Give in-flight main-thread AsyncGPUReadback callbacks up to 400ms to finish enqueueing.
            int waited = 0;
            while (Volatile.Read(ref _inFlightReadbacks) > 0 && waited < 400)
            {
                Thread.Sleep(10);
                waited += 10;
            }

            Thread worker;
            lock (_sessionLock) { _workerStop = true; _signal?.Set(); worker = _worker; }
            if (worker != null && worker.IsAlive) worker.Join(15000);

            bool ok = false;
            if (_ctx != IntPtr.Zero)
            {
                ok = _finalize(_ctx) != 0;
                if (!ok) Plugin.Log.LogError($"Linux recorder finalize failed: {GetLastError(_ctx)}");
                else Plugin.Log.LogInfo($"Finalized Linux MP4 recording ({_encodedFrames} video frames, {_encodedAudioFloats} audio samples).");
            }
            return ok;
        }

        public static void DestroySession()
        {
            _stopping = true;
            Thread worker;
            IntPtr ctx;
            lock (_sessionLock)
            {
                _workerStop = true;
                _signal?.Set();
                worker = _worker;
                _worker = null;
                ctx = _ctx;
                _ctx = IntPtr.Zero;
            }
            if (worker != null && worker.IsAlive) worker.Join(5000);
            if (ctx != IntPtr.Zero) _destroy(ctx);
            lock (_sessionLock) { _queue?.Clear(); _framePool?.Clear(); _signal?.Dispose(); _signal = null; }
        }

        private static void WorkerLoop()
        {
            while (true)
            {
                WorkItem item = default;
                bool hasItem = false;
                lock (_sessionLock)
                {
                    if (_queue != null && _queue.Count > 0)
                    {
                        item = _queue.Dequeue();
                        hasItem = true;
                    }
                    else if (_workerStop)
                    {
                        return;
                    }
                }

                if (!hasItem)
                {
                    try { _signal?.WaitOne(50); } catch { return; }
                    continue;
                }

                if (_ctx == IntPtr.Zero) { if (item.IsVideo) ReturnBuffer(item.VideoRgba); continue; }

                if (item.IsVideo)
                {
                    Interlocked.Decrement(ref _queuedVideoFrames);
                    if (_writeVideo(_ctx, item.VideoRgba, item.Width, item.Height, 1, item.PtsUs) != 0)
                        _encodedFrames++;
                    ReturnBuffer(item.VideoRgba);
                }
                else
                {
                    if (_writeAudio(_ctx, item.AudioSamples, item.AudioCount) != 0)
                        _encodedAudioFloats += item.AudioCount;
                }
            }
        }

        private static byte[] RentBuffer(int size)
        {
            lock (_sessionLock)
            {
                while (_framePool != null && _framePool.Count > 0)
                {
                    byte[] b = _framePool.Pop();
                    if (b.Length == size) return b;
                }
            }
            return new byte[size];
        }

        private static void ReturnBuffer(byte[] buf)
        {
            if (buf == null) return;
            lock (_sessionLock) { if (_framePool != null && _framePool.Count < 6) _framePool.Push(buf); }
        }

        private static string GetLastError(IntPtr ctx)
        {
            if (_lastErr == null) return "unknown";
            IntPtr p = _lastErr(ctx);
            return p == IntPtr.Zero ? "unknown" : Marshal.PtrToStringAnsi(p);
        }
    }
}
