using System;
using UnityEngine;

namespace LivCameraLinuxFix
{
    internal sealed class FlatpakPermissionNotice : MonoBehaviour
    {
        private static FlatpakPermissionNotice _instance;
        private static volatile bool _pendingCaptureBlockedNotice;
        private static volatile bool _pendingCaptureWasVideo;

        private FlatpakPermissionStatus _status;
        private bool _showDesktopWindow;
        private bool _stylesReady;
        private float _copiedFlashUntil;

        private GUIStyle _boxStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _bodyStyle;
        private GUIStyle _cmdStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _primaryButtonStyle;
        private Texture2D _bgTex;
        private Texture2D _cmdBgTex;
        private Texture2D _btnTex;
        private Texture2D _btnHoverTex;
        private Texture2D _primaryBtnTex;
        private Texture2D _primaryBtnHoverTex;

        // World-space VR toast (visible inside the headset without blocking gameplay)
        private GameObject _vrRoot;
        private TextMesh _vrText;
        private float _vrHideAt;
        private bool _vrShownInitial;

        public static void EnsureInitializedForFlatpak()
        {
            EnsureInstance();
        }

        public static void ShowForStatus(FlatpakPermissionStatus status)
        {
            if (status == null || !status.HasMissingPermissions)
                return;

            if (ModConfig.ShowFlatpakPermissionPrompt != null && !ModConfig.ShowFlatpakPermissionPrompt.Value)
                return;

            EnsureInstance();
            _instance.ApplyStatus(status, openDesktopWindow: true, showVrToast: true);
        }

        /// <summary>
        /// Thread-safe: can be called from an async capture task when Flatpak blocks saving.
        /// </summary>
        public static void NotifyCaptureBlocked(bool isVideo)
        {
            if (ModConfig.ShowFlatpakPermissionPrompt != null && !ModConfig.ShowFlatpakPermissionPrompt.Value)
                return;

            _pendingCaptureWasVideo = isVideo;
            _pendingCaptureBlockedNotice = true;
        }

        private static void EnsureInstance()
        {
            if (_instance != null) return;
            var go = new GameObject("LivCameraLinuxFix_FlatpakNotice");
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<FlatpakPermissionNotice>();
        }

        private void ApplyStatus(FlatpakPermissionStatus status, bool openDesktopWindow, bool showVrToast)
        {
            _status = status;
            if (openDesktopWindow)
                _showDesktopWindow = true;

            if (showVrToast)
            {
                _vrHideAt = Time.realtimeSinceStartup + 14f;
                _vrShownInitial = false;
            }
        }

        private void Update()
        {
            if (_pendingCaptureBlockedNotice)
            {
                _pendingCaptureBlockedNotice = false;
                bool wasVideo = _pendingCaptureWasVideo;

                var status = FlatpakPermissionChecker.GetStatus();
                if (status != null)
                {
                    if (wasVideo) status.MissingVideosPermission = true;
                    else status.MissingPicturesPermission = true;

                    if (string.IsNullOrEmpty(status.OverrideCommand))
                    {
                        status.OverrideCommand = FlatpakPermissionChecker.BuildOverrideCommand(
                            status.FlatpakAppId,
                            status.MissingPicturesPermission,
                            status.MissingVideosPermission,
                            ModConfig.CustomPicturesDirectory?.Value,
                            ModConfig.CustomVideosDirectory?.Value,
                            status.PicturesUnixPath,
                            status.VideosUnixPath);
                    }

                    _status = status;
                    _showDesktopWindow = true;
                    _vrHideAt = Time.realtimeSinceStartup + 10f;
                    _vrShownInitial = false;
                }
            }

            UpdateVrToast();
        }

        private void UpdateVrToast()
        {
            if (_status == null || !_status.HasMissingPermissions)
            {
                DestroyVrToast();
                return;
            }

            float now = Time.realtimeSinceStartup;
            if (now >= _vrHideAt)
            {
                if (_vrRoot != null)
                    _vrRoot.SetActive(false);
                return;
            }

            Camera cam = Camera.main;
            if (cam == null) return;

            if (_vrRoot == null)
                CreateVrToast();

            if (_vrRoot == null) return;

            if (!_vrRoot.activeSelf)
                _vrRoot.SetActive(true);

            if (!_vrShownInitial)
            {
                _vrShownInitial = true;
                UpdateVrTextContent();
            }

            // Gently follow the headset ~1.6m forward and slightly below eye level
            Vector3 targetPos = cam.transform.position
                + cam.transform.forward * 1.6f
                - cam.transform.up * 0.22f;

            if (Vector3.Distance(_vrRoot.transform.position, targetPos) > 1.2f || Time.frameCount < 5)
                _vrRoot.transform.position = targetPos;
            else
                _vrRoot.transform.position = Vector3.Lerp(_vrRoot.transform.position, targetPos, Time.deltaTime * 4f);

            Vector3 lookDir = _vrRoot.transform.position - cam.transform.position;
            if (lookDir.sqrMagnitude > 0.0001f)
            {
                Quaternion targetRot = Quaternion.LookRotation(lookDir.normalized, Vector3.up);
                _vrRoot.transform.rotation = Quaternion.Slerp(_vrRoot.transform.rotation, targetRot, Time.deltaTime * 6f);
            }
        }

        private void CreateVrToast()
        {
            _vrRoot = new GameObject("LivCameraLinuxFix_VRToast");
            DontDestroyOnLoad(_vrRoot);

            // Dark translucent backdrop quad (built directly without Physics/Collider dependency)
            var bg = new GameObject("Backdrop");
            bg.transform.SetParent(_vrRoot.transform, false);
            bg.transform.localPosition = new Vector3(0f, 0f, 0.01f);
            bg.transform.localScale = new Vector3(1.12f, 0.42f, 1f);

            var mf = bg.AddComponent<MeshFilter>();
            mf.sharedMesh = CreateQuadMesh();

            var rend = bg.AddComponent<MeshRenderer>();
            Shader shader = Shader.Find("Sprites/Default")
                ?? Shader.Find("UI/Default")
                ?? Shader.Find("Hidden/Internal-Colored")
                ?? Shader.Find("Universal Render Pipeline/Unlit");

            if (shader != null)
            {
                var mat = new Material(shader);
                mat.color = new Color(0.08f, 0.09f, 0.12f, 0.90f);
                rend.material = mat;
            }

            // Crisp world-space TextMesh
            var textGo = new GameObject("Label");
            textGo.transform.SetParent(_vrRoot.transform, false);
            textGo.transform.localPosition = Vector3.zero;
            textGo.transform.localScale = new Vector3(0.018f, 0.018f, 0.018f);

            _vrText = textGo.AddComponent<TextMesh>();
            _vrText.alignment = TextAlignment.Center;
            _vrText.anchor = TextAnchor.MiddleCenter;
            _vrText.fontSize = 24;
            _vrText.characterSize = 0.095f;
            _vrText.color = new Color(1f, 0.92f, 0.72f, 1f);

            UpdateVrTextContent();
        }

        private void UpdateVrTextContent()
        {
            if (_vrText == null || _status == null) return;

            string missingDesc = GetMissingFolderSummary(_status);
            _vrText.text =
                "LIV Camera Linux Fix\n" +
                $"Flatpak Steam needs {missingDesc} permission!\n" +
                "Captures will save to the Proton folder until granted.\n" +
                "Check the desktop window or BepInEx log for the fix command.";
        }

        private void OnGUI()
        {
            if (!_showDesktopWindow || _status == null || !_status.HasMissingPermissions)
                return;

            EnsureStyles();

            float width = Mathf.Min(700f, Screen.width - 40f);
            float height = 270f;
            float x = (Screen.width - width) * 0.5f;
            float y = 24f;

            var panelRect = new Rect(x, y, width, height);
            GUI.Box(panelRect, GUIContent.none, _boxStyle);

            GUILayout.BeginArea(new Rect(panelRect.x + 18f, panelRect.y + 14f, panelRect.width - 36f, panelRect.height - 28f));

            GUILayout.Label("LIV Camera Linux Fix — Flatpak Steam Permission Needed", _titleStyle);
            GUILayout.Space(6f);

            string missingDesc = GetMissingFolderSummary(_status);
            GUILayout.Label(
                $"Flatpak Steam ({_status.FlatpakAppId}) does not have permission to write to your real Linux {missingDesc} folder. " +
                "Until permission is granted, LIV captures will fall back to the Proton compatdata folder.",
                _bodyStyle);

            GUILayout.Space(8f);
            GUILayout.Label("Run this in a terminal (or grant access in Flatseal), then restart Steam:", _bodyStyle);
            GUILayout.Space(4f);

            string cmd = _status.OverrideCommand ?? "";
            GUILayout.TextArea(cmd, _cmdStyle, GUILayout.MinHeight(42f));

            GUILayout.FlexibleSpace();

            GUILayout.BeginHorizontal();

            bool recentlyCopied = Time.realtimeSinceStartup < _copiedFlashUntil;
            if (GUILayout.Button(recentlyCopied ? "Copied to Clipboard!" : "Copy Command", _primaryButtonStyle, GUILayout.Height(34f), GUILayout.Width(170f)))
            {
                GUIUtility.systemCopyBuffer = cmd;
                _copiedFlashUntil = Time.realtimeSinceStartup + 3f;
            }

            GUILayout.FlexibleSpace();

            if (GUILayout.Button("Don't Show Again", _buttonStyle, GUILayout.Height(34f), GUILayout.Width(145f)))
            {
                if (ModConfig.ShowFlatpakPermissionPrompt != null)
                {
                    ModConfig.ShowFlatpakPermissionPrompt.Value = false;
                }
                _showDesktopWindow = false;
                _vrHideAt = 0f;
            }

            GUILayout.Space(8f);

            if (GUILayout.Button("Dismiss", _buttonStyle, GUILayout.Height(34f), GUILayout.Width(100f)))
            {
                _showDesktopWindow = false;
                _vrHideAt = 0f;
            }

            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        private static string GetMissingFolderSummary(FlatpakPermissionStatus status)
        {
            if (status.MissingPicturesPermission && status.MissingVideosPermission)
                return "Pictures & Videos";
            if (status.MissingPicturesPermission)
                return "Pictures";
            return "Videos";
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            _bgTex = MakeSolidTexture(new Color(0.10f, 0.11f, 0.15f, 0.96f));
            _cmdBgTex = MakeSolidTexture(new Color(0.05f, 0.06f, 0.08f, 1.0f));
            _btnTex = MakeSolidTexture(new Color(0.22f, 0.24f, 0.30f, 1.0f));
            _btnHoverTex = MakeSolidTexture(new Color(0.30f, 0.33f, 0.40f, 1.0f));
            _primaryBtnTex = MakeSolidTexture(new Color(0.18f, 0.48f, 0.78f, 1.0f));
            _primaryBtnHoverTex = MakeSolidTexture(new Color(0.24f, 0.56f, 0.88f, 1.0f));

            _boxStyle = new GUIStyle(GUI.skin.box);
            _boxStyle.normal.background = _bgTex;

            _titleStyle = new GUIStyle(GUI.skin.label);
            _titleStyle.fontSize = 18;
            _titleStyle.fontStyle = FontStyle.Bold;
            _titleStyle.normal.textColor = new Color(1f, 0.82f, 0.35f, 1f);
            _titleStyle.wordWrap = true;

            _bodyStyle = new GUIStyle(GUI.skin.label);
            _bodyStyle.fontSize = 14;
            _bodyStyle.normal.textColor = new Color(0.93f, 0.94f, 0.96f, 1f);
            _bodyStyle.wordWrap = true;

            _cmdStyle = new GUIStyle(GUI.skin.textArea);
            _cmdStyle.fontSize = 13;
            _cmdStyle.wordWrap = true;
            _cmdStyle.padding = new RectOffset(8, 8, 8, 8);
            _cmdStyle.normal.background = _cmdBgTex;
            _cmdStyle.focused.background = _cmdBgTex;
            _cmdStyle.normal.textColor = new Color(0.62f, 0.95f, 0.68f, 1f);
            _cmdStyle.focused.textColor = new Color(0.62f, 0.95f, 0.68f, 1f);

            _buttonStyle = new GUIStyle(GUI.skin.button);
            _buttonStyle.fontSize = 14;
            _buttonStyle.normal.background = _btnTex;
            _buttonStyle.hover.background = _btnHoverTex;
            _buttonStyle.active.background = _btnHoverTex;
            _buttonStyle.normal.textColor = Color.white;
            _buttonStyle.hover.textColor = Color.white;
            _buttonStyle.active.textColor = Color.white;

            _primaryButtonStyle = new GUIStyle(_buttonStyle);
            _primaryButtonStyle.fontStyle = FontStyle.Bold;
            _primaryButtonStyle.normal.background = _primaryBtnTex;
            _primaryButtonStyle.hover.background = _primaryBtnHoverTex;
            _primaryButtonStyle.active.background = _primaryBtnHoverTex;
        }

        private static Mesh CreateQuadMesh()
        {
            var mesh = new Mesh();
            mesh.vertices = new Vector3[]
            {
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3( 0.5f, -0.5f, 0f),
                new Vector3( 0.5f,  0.5f, 0f),
                new Vector3(-0.5f,  0.5f, 0f)
            };
            mesh.uv = new Vector2[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            };
            mesh.triangles = new int[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateNormals();
            return mesh;
        }

        private static Texture2D MakeSolidTexture(Color color)
        {
            var tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        private void DestroyVrToast()
        {
            if (_vrRoot != null)
            {
                Destroy(_vrRoot);
                _vrRoot = null;
                _vrText = null;
            }
        }

        private void OnDestroy()
        {
            DestroyVrToast();
            if (_instance == this) _instance = null;
        }
    }
}
