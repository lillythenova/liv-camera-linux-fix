using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace LivCameraLinuxFix
{
    internal sealed class FlatpakNoticeBehaviour : MonoBehaviour
    {
        internal static FlatpakNoticeBehaviour Instance;
        internal static volatile bool PendingBlockedNotice;
        internal static volatile bool PendingWasVideo;

        private bool _showDesktop;
        private float _copiedUntil, _vrHideAt;
        private GameObject _vrRoot;
        private TextMesh _vrText;
        private GUIStyle _box, _title, _body, _cmd, _btn, _primaryBtn;

        internal void Show(bool desktop, bool vr)
        {
            if (desktop) _showDesktop = true;
            if (vr) _vrHideAt = Time.realtimeSinceStartup + 14f;
        }

        private void Update()
        {
            if (PendingBlockedNotice)
            {
                PendingBlockedNotice = false;
                if (PendingWasVideo) FlatpakSupport.MissingVideos = true;
                else FlatpakSupport.MissingPictures = true;
                FlatpakSupport.RebuildOverrideCommand();
                if (Plugin.ShowFlatpakPrompt.Value)
                {
                    _showDesktop = true;
                    _vrHideAt = Time.realtimeSinceStartup + 10f;
                    if (_vrText != null) _vrText.text = BuildVrText();
                }
            }

            if (!FlatpakSupport.HasMissingPermissions || Time.realtimeSinceStartup >= _vrHideAt)
            {
                if (_vrRoot != null) _vrRoot.SetActive(false);
                return;
            }

            Camera cam = Camera.main;
            if (cam == null) return;
            if (_vrRoot == null) CreateVrToast();
            if (!_vrRoot.activeSelf) { _vrRoot.SetActive(true); _vrText.text = BuildVrText(); }

            Vector3 target = cam.transform.position + cam.transform.forward * 1.6f - cam.transform.up * 0.22f;
            _vrRoot.transform.position = Vector3.Distance(_vrRoot.transform.position, target) > 1.2f
                ? target : Vector3.Lerp(_vrRoot.transform.position, target, Time.deltaTime * 4f);
            Vector3 dir = _vrRoot.transform.position - cam.transform.position;
            if (dir.sqrMagnitude > 1e-4f)
                _vrRoot.transform.rotation = Quaternion.Slerp(_vrRoot.transform.rotation, Quaternion.LookRotation(dir.normalized, Vector3.up), Time.deltaTime * 6f);
        }

        private void CreateVrToast()
        {
            _vrRoot = new GameObject("LivCameraLinuxFix_VRToast");
            DontDestroyOnLoad(_vrRoot);

            var bg = new GameObject("Backdrop");
            bg.transform.SetParent(_vrRoot.transform, false);
            bg.transform.localPosition = new Vector3(0f, 0f, 0.01f);
            bg.transform.localScale = new Vector3(1.12f, 0.42f, 1f);
            var mesh = new Mesh
            {
                vertices = new[] { new Vector3(-0.5f, -0.5f, 0), new Vector3(0.5f, -0.5f, 0), new Vector3(0.5f, 0.5f, 0), new Vector3(-0.5f, 0.5f, 0) },
                triangles = new[] { 0, 2, 1, 0, 3, 2 }
            };
            bg.AddComponent<MeshFilter>().sharedMesh = mesh;
            var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default") ?? Shader.Find("Hidden/Internal-Colored");
            if (shader != null)
            {
                var mat = new Material(shader) { color = new Color(0.08f, 0.09f, 0.12f, 0.90f) };
                bg.AddComponent<MeshRenderer>().material = mat;
            }

            var label = new GameObject("Label");
            label.transform.SetParent(_vrRoot.transform, false);
            label.transform.localScale = Vector3.one * 0.018f;
            _vrText = label.AddComponent<TextMesh>();
            _vrText.alignment = TextAlignment.Center;
            _vrText.anchor = TextAnchor.MiddleCenter;
            _vrText.fontSize = 24;
            _vrText.characterSize = 0.095f;
            _vrText.color = new Color(1f, 0.92f, 0.72f, 1f);
            _vrText.text = BuildVrText();
        }

        private static string BuildVrText() =>
            $"LIV Camera Linux Fix\nFlatpak Steam needs {FlatpakSupport.MissingSummary} permission!\n" +
            "Captures save to the Proton folder until granted.\nCheck the desktop window or BepInEx log for the fix command.";

        private void OnGUI()
        {
            if (!_showDesktop || !FlatpakSupport.HasMissingPermissions) return;
            EnsureStyles();

            float w = Mathf.Min(680f, Screen.width - 40f), h = 255f;
            var r = new Rect((Screen.width - w) * 0.5f, 24f, w, h);
            GUI.Box(r, GUIContent.none, _box);
            GUILayout.BeginArea(new Rect(r.x + 18f, r.y + 14f, r.width - 36f, r.height - 28f));

            GUILayout.Label("LIV Camera Linux Fix — Flatpak Steam Permission Needed", _title);
            GUILayout.Space(6f);
            GUILayout.Label(
                $"Flatpak Steam ({FlatpakSupport.AppId}) cannot write to your real Linux {FlatpakSupport.MissingSummary} folder. " +
                "Run this in a terminal (or grant access in Flatseal), then restart Steam:", _body);
            GUILayout.Space(6f);
            GUILayout.TextArea(FlatpakSupport.OverrideCommand ?? "", _cmd, GUILayout.MinHeight(42f));
            GUILayout.FlexibleSpace();

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(Time.realtimeSinceStartup < _copiedUntil ? "Copied!" : "Copy Command", _primaryBtn, GUILayout.Height(32f), GUILayout.Width(155f)))
            {
                GUIUtility.systemCopyBuffer = FlatpakSupport.OverrideCommand ?? "";
                _copiedUntil = Time.realtimeSinceStartup + 3f;
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Don't Show Again", _btn, GUILayout.Height(32f), GUILayout.Width(140f)))
            {
                Plugin.ShowFlatpakPrompt.Value = false;
                _showDesktop = false; _vrHideAt = 0f;
            }
            GUILayout.Space(8f);
            if (GUILayout.Button("Dismiss", _btn, GUILayout.Height(32f), GUILayout.Width(95f)))
            {
                _showDesktop = false; _vrHideAt = 0f;
            }
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private void EnsureStyles()
        {
            if (_box != null) return;
            Texture2D Tex(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }
            _box = new GUIStyle(GUI.skin.box); _box.normal.background = Tex(new Color(0.10f, 0.11f, 0.15f, 0.96f));
            _title = new GUIStyle(GUI.skin.label) { fontSize = 18, fontStyle = FontStyle.Bold, wordWrap = true };
            _title.normal.textColor = new Color(1f, 0.82f, 0.35f, 1f);
            _body = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true };
            _body.normal.textColor = new Color(0.93f, 0.94f, 0.96f, 1f);
            _cmd = new GUIStyle(GUI.skin.textArea) { fontSize = 13, wordWrap = true, padding = new RectOffset(8, 8, 8, 8) };
            _cmd.normal.background = _cmd.focused.background = Tex(new Color(0.05f, 0.06f, 0.08f, 1f));
            _cmd.normal.textColor = _cmd.focused.textColor = new Color(0.62f, 0.95f, 0.68f, 1f);
            _btn = new GUIStyle(GUI.skin.button) { fontSize = 14 };
            _btn.normal.background = Tex(new Color(0.22f, 0.24f, 0.30f, 1f));
            _btn.hover.background = _btn.active.background = Tex(new Color(0.30f, 0.33f, 0.40f, 1f));
            _btn.normal.textColor = _btn.hover.textColor = _btn.active.textColor = Color.white;
            _primaryBtn = new GUIStyle(_btn) { fontStyle = FontStyle.Bold };
            _primaryBtn.normal.background = Tex(new Color(0.18f, 0.48f, 0.78f, 1f));
            _primaryBtn.hover.background = _primaryBtn.active.background = Tex(new Color(0.24f, 0.56f, 0.88f, 1f));
        }

        private void OnDestroy() { if (_vrRoot != null) Destroy(_vrRoot); if (Instance == this) Instance = null; }
    }

    internal static class FlatpakSupport
    {
        private const string DefaultSteamId = "com.valvesoftware.Steam";

        public static bool IsFlatpakSteam { get; private set; }
        public static string AppId { get; private set; } = DefaultSteamId;
        public static bool MissingPictures { get; internal set; }
        public static bool MissingVideos { get; internal set; }
        public static string OverrideCommand { get; private set; }
        public static bool HasMissingPermissions => MissingPictures || MissingVideos;
        public static string MissingSummary =>
            (MissingPictures && MissingVideos) ? "Pictures & Videos" : (MissingPictures ? "Pictures" : "Videos");

        private static string _picUnix, _vidUnix;

        public static bool IsBlocked(bool isVideo) => IsFlatpakSteam && (isVideo ? MissingVideos : MissingPictures);

        public static void NotifyBlocked(bool isVideo)
        {
            if (!Plugin.ShowFlatpakPrompt.Value) return;
            FlatpakNoticeBehaviour.PendingWasVideo = isVideo;
            FlatpakNoticeBehaviour.PendingBlockedNotice = true;
        }

        public static void CheckAndNotify()
        {
            string infoText = TryReadFlatpakInfo();
            ParseFlatpakInfo(infoText, out string infoApp, out string infoFs);

            string[] paths = {
                WinePaths.GetUnixEnv("STEAM_COMPAT_CLIENT_INSTALL_PATH"),
                WinePaths.GetUnixEnv("STEAM_COMPAT_DATA_PATH"),
                WinePaths.GetUnixEnv("WINEPREFIX"),
                WinePaths.DosToUnix(Application.dataPath)
            };

            IsFlatpakSteam = DetectFlatpakSteam(WinePaths.GetUnixEnv("FLATPAK_ID"), infoApp, paths, out string id);
            AppId = string.IsNullOrEmpty(id) ? DefaultSteamId : id;
            if (!IsFlatpakSteam) return;

            var go = new GameObject("LivCameraLinuxFix_FlatpakNotice");
            UnityEngine.Object.DontDestroyOnLoad(go);
            FlatpakNoticeBehaviour.Instance = go.AddComponent<FlatpakNoticeBehaviour>();

            string home = WinePaths.ResolveHomeUnix();
            string album = Plugin.UseAlbumSubfolder.Value ? "Gorilla Tag" : null;

            if (Plugin.FixPicturesDirectory.Value)
            {
                string dos = WinePaths.ResolveGalleryBase(false, out _picUnix);
                string xdg = string.IsNullOrWhiteSpace(Plugin.CustomPicturesDirectory.Value) ? "xdg-pictures" : null;
                if (dos != null && _picUnix != null) MissingPictures = !HasWriteAccess(infoFs, xdg, _picUnix, dos, home, album);
            }
            if (Plugin.FixVideosDirectory.Value)
            {
                string dos = WinePaths.ResolveGalleryBase(true, out _vidUnix);
                string xdg = string.IsNullOrWhiteSpace(Plugin.CustomVideosDirectory.Value) ? "xdg-videos" : null;
                if (dos != null && _vidUnix != null) MissingVideos = !HasWriteAccess(infoFs, xdg, _vidUnix, dos, home, album);
            }

            if (HasMissingPermissions)
            {
                RebuildOverrideCommand();
                Plugin.Log.LogWarning($"Flatpak Steam ({AppId}) needs {MissingSummary} write permission. Run:\n  {OverrideCommand}");
                if (Plugin.ShowFlatpakPrompt.Value) FlatpakNoticeBehaviour.Instance.Show(desktop: true, vr: true);
            }
        }

        internal static void RebuildOverrideCommand() =>
            OverrideCommand = BuildOverrideCommand(AppId, MissingPictures, MissingVideos,
                Plugin.CustomPicturesDirectory?.Value, Plugin.CustomVideosDirectory?.Value, _picUnix, _vidUnix);

        private static bool HasWriteAccess(string filesystems, string xdgToken, string unix, string dos, string home, string album)
        {
            if (!string.IsNullOrEmpty(filesystems))
            {
                if (!EvaluateFilesystems(filesystems, xdgToken, unix, home, album)) return false;
                return !Directory.Exists(dos) || ProbeWritable(dos);
            }
            return Directory.Exists(dos) && ProbeWritable(dos);
        }

        private static bool ProbeWritable(string dir)
        {
            string probe = Path.Combine(dir, ".liv_linux_fix_probe.tmp");
            try { File.WriteAllBytes(probe, new byte[1]); return true; }
            catch { return false; }
            finally { try { if (File.Exists(probe)) File.Delete(probe); } catch { } }
        }

        private static string TryReadFlatpakInfo()
        {
            try { string p = WinePaths.UnixToDos("/.flatpak-info"); return (p != null && File.Exists(p)) ? File.ReadAllText(p, Encoding.UTF8) : null; }
            catch { return null; }
        }

        internal static bool DetectFlatpakSteam(string flatpakIdEnv, string infoAppName, IEnumerable<string> paths, out string appId)
        {
            appId = null;
            bool IsRealSteamId(string s) => !string.IsNullOrWhiteSpace(s)
                && !s.Trim().StartsWith("com.steampowered.App", StringComparison.OrdinalIgnoreCase)
                && s.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0;

            if (IsRealSteamId(flatpakIdEnv)) { appId = flatpakIdEnv.Trim(); return true; }
            if (IsRealSteamId(infoAppName))  { appId = infoAppName.Trim();  return true; }

            if (paths != null)
            {
                foreach (string raw in paths)
                {
                    string n = WinePaths.NormalizeUnix(raw);
                    if (string.IsNullOrEmpty(n)) continue;
                    int idx = n.IndexOf("/.var/app/", StringComparison.Ordinal);
                    if (idx < 0) continue;
                    int start = idx + 10, end = n.IndexOf('/', start);
                    string id = end < 0 ? n.Substring(start) : n.Substring(start, end - start);
                    if (!string.IsNullOrWhiteSpace(id) && !id.StartsWith("com.steampowered.App", StringComparison.OrdinalIgnoreCase))
                    { appId = id; return true; }
                }
            }
            return false;
        }

        internal static void ParseFlatpakInfo(string content, out string appName, out string filesystems)
        {
            appName = filesystems = null;
            if (string.IsNullOrEmpty(content)) return;
            string sec = "";
            using (var r = new StringReader(content))
            {
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    string t = line.Trim();
                    if (t.Length == 0 || t[0] == '#' || t[0] == ';') continue;
                    if (t[0] == '[' && t[t.Length - 1] == ']') { sec = t.Substring(1, t.Length - 2).Trim(); continue; }
                    int eq = t.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = t.Substring(0, eq).Trim(), v = t.Substring(eq + 1).Trim();
                    if (sec.Equals("Application", StringComparison.OrdinalIgnoreCase) && k.Equals("name", StringComparison.OrdinalIgnoreCase)) appName = v;
                    else if (sec.Equals("Context", StringComparison.OrdinalIgnoreCase) && k.Equals("filesystems", StringComparison.OrdinalIgnoreCase)) filesystems = v;
                }
            }
        }

        internal static bool EvaluateFilesystems(string filesystems, string xdgToken, string targetUnix, string homeUnix, string album)
        {
            if (string.IsNullOrWhiteSpace(filesystems)) return false;
            string target = WinePaths.NormalizeUnix(targetUnix), home = WinePaths.NormalizeUnix(homeUnix);
            string albumTarget = (!string.IsNullOrEmpty(target) && !string.IsNullOrEmpty(album)) ? WinePaths.NormalizeUnix(target + "/" + album) : target;
            bool IsUnder(string p, string root) => !string.IsNullOrEmpty(p) && !string.IsNullOrEmpty(root) && (p == root || root == "/" || p.StartsWith(root + "/", StringComparison.Ordinal));
            bool underHome = IsUnder(target, home), granted = false;

            foreach (string raw in filesystems.Split(';'))
            {
                string tok = raw.Trim();
                if (tok.Length == 0) continue;
                bool neg = tok[0] == '!';
                if (neg) tok = tok.Substring(1).Trim();
                bool ro = false;
                int colon = tok.LastIndexOf(':');
                if (colon > 0)
                {
                    string mode = tok.Substring(colon + 1).Trim();
                    if (mode.Equals("ro", StringComparison.OrdinalIgnoreCase)) { ro = true; tok = tok.Substring(0, colon); }
                    else if (mode.Equals("rw", StringComparison.OrdinalIgnoreCase) || mode.Equals("create", StringComparison.OrdinalIgnoreCase)) tok = tok.Substring(0, colon);
                }

                bool match = tok.Equals("host", StringComparison.OrdinalIgnoreCase)
                    || (tok.Equals("home", StringComparison.OrdinalIgnoreCase) && underHome)
                    || (!string.IsNullOrEmpty(xdgToken) && tok.Equals(xdgToken, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrEmpty(xdgToken) && !string.IsNullOrEmpty(album) && tok.StartsWith(xdgToken + "/", StringComparison.OrdinalIgnoreCase)
                        && IsUnder(album, tok.Substring(xdgToken.Length + 1).Trim('/')))
                    || ((tok.StartsWith("/", StringComparison.Ordinal) || tok.StartsWith("~/", StringComparison.Ordinal) || tok == "~")
                        && (IsUnder(target, WinePaths.ExpandUnix(tok, home)) || IsUnder(albumTarget, WinePaths.ExpandUnix(tok, home))));

                if (match) granted = !(neg || ro);
            }
            return granted;
        }

        internal static string BuildOverrideCommand(string appId, bool missPic, bool missVid, string customPic, string customVid, string picUnix, string vidUnix)
        {
            string Quote(string s) => (s.IndexOf(' ') >= 0 || s.IndexOf('\t') >= 0) ? $"\"{s.Replace("\"", "\\\"")}\"" : s;
            var parts = new List<string> { "flatpak override --user" };
            if (missPic) parts.Add("--filesystem=" + (!string.IsNullOrWhiteSpace(customPic) && !string.IsNullOrEmpty(picUnix) ? Quote(picUnix) : "xdg-pictures"));
            if (missVid) parts.Add("--filesystem=" + (!string.IsNullOrWhiteSpace(customVid) && !string.IsNullOrEmpty(vidUnix) ? Quote(vidUnix) : "xdg-videos"));
            parts.Add(string.IsNullOrWhiteSpace(appId) ? DefaultSteamId : appId.Trim());
            return string.Join(" ", parts);
        }
    }
}
