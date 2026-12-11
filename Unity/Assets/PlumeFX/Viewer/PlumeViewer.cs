// PlumeFX viewer: the preview scene with the real core and shader, live in a window. Every PLUMEFX value of
// GameData/PlumeFX/Settings.cfg can be changed with a slider while the launch plays; a reference photo (folder
// References/ in the repository) shows beside or over the view; "Measure" renders the current view with and without the
// smoke and reports what the smoke costs; "Save" writes the values back into Settings.cfg.
// Built as Viewer/PlumeFX Viewer.exe by Editor/BuildViewer.cs; also runs in the editor's Play mode (Viewer.unity).
//
// Command line: -settings <Settings.cfg> -references <folder>; for automated checks also -view <name> -time <s>
// -screenshot <file.png> [-measure] [-ui]: renders that view at that time, saves it (with -ui including the panel; with
// -measure it logs the cost) and quits.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace PlumeFX
{
    public class PlumeViewer : MonoBehaviour
    {
        public Shader smokeShader, compositeShader;
        public ComputeShader voxelShader;
        public Material standardMaterial, skyMaterial;

        const float DT = 0.02f;                  // simulation step, like KSP's physics
        const float Duration = 120f;
        const float TopH = 34f, BottomH = 30f, PanelW = 470f;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly float[] Speeds = { 0.1f, 0.25f, 0.5f, 1f, 2f, 4f };

        PreviewScene scene;
        PlumeSystem sys;
        Camera cam;
        Texture3D noise;
        Mesh cube;
        ViewerSettings settings;
        string repoDir, settingsPath, refDir, shotDir;

        float t, carry;
        bool playing = true;
        int speedIndex = 3;
        int viewIndex = Array.IndexOf(PreviewScene.Views, "launch");
        bool freeCam;
        Vector3 orbitTarget = new Vector3(0f, 25f, 0f);
        float orbitYaw = -60f, orbitPitch = 10f, orbitDist = 250f;

        // the scene (viewer only; default: the Learstar test in game, four Kickbacks from the KSC pad)
        int padLevel = 2;   // the KSC pad at level 2 (trenches north, east and south)
        int boosters = 4;
        float nozD = 1.18f, thrustK = 670f, accel = 13.5f, hold, burn = 60f, sunEl = 38f, wind = 2.75f;

        bool sceneDirty, simDirty, restartOnChange = true;
        float scrubTo = -1f;                     // the time slider was moved (applied in Update)
        float lastChange;
        bool showPanel = true, panelLeft, hideUi;
        Vector2 scroll;
        string status = "";
        float statusUntil, fps;
        string measureText = "";
        readonly HashSet<string> folded = new HashSet<string>();
        readonly Dictionary<string, string> editText = new Dictionary<string, string>();

        readonly List<string> refFiles = new List<string>();
        int refIndex, refMode;                   // 0 off, 1 beside, 2 over
        float refAlpha = 0.5f;
        Texture2D refTex;
        GUIStyle tipStyle, headStyle, panelStyle;

        void Start()
        {
            Application.runInBackground = true;
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = 240;
            float dbgMode;
            Shader.SetGlobalFloat("_PFXDebug", float.TryParse(Arg("-debug") ?? "0", NumberStyles.Float, Inv, out dbgMode) ? dbgMode : 0f);
            Cfg.debugLog = false;
            int sk; if (int.TryParse(Arg("-skipKernels") ?? "0", out sk)) PlumeSystem.skipKernels = sk;   // measurement: 1 Bake, 2 Light, 4 Coarse, 8 BakeJet

            string root = Path.GetFullPath(Path.Combine(Application.dataPath, ".."));   // the exe's folder, or Unity/ in the editor
            repoDir = Path.GetFullPath(Path.Combine(root, ".."));
            settingsPath = Arg("-settings") ?? Path.Combine(repoDir, "GameData/PlumeFX/Settings.cfg");
            refDir = Arg("-references") ?? Path.Combine(repoDir, "References");
            shotDir = Path.Combine(repoDir, "Viewer/Screenshots");
            settings = ViewerSettings.Load(settingsPath);
            if (settings.entries.Count == 0) Status("Settings.cfg not found: " + settingsPath + " (the core's defaults are used)");
            ScanReferences();

            GameObject tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube = tmp.GetComponent<MeshFilter>().sharedMesh;
            Destroy(tmp);
            noise = PlumeSystem.MakeNoise(64);
            cam = new GameObject("Viewer Camera").AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.Skybox;
            cam.depthTextureMode = DepthTextureMode.Depth;
            cam.allowHDR = false;
            cam.allowMSAA = false;

            float se; if (float.TryParse(Arg("-sun") ?? "", NumberStyles.Float, Inv, out se)) sunEl = se;   // sun elevation in degrees
            BuildScene();
            string shot = Arg("-screenshot");
            if (shot != null) StartCoroutine(SelfCheck(shot));
            else Restart(0f);
        }

        static string Arg(string name)
        {
            string[] a = Environment.GetCommandLineArgs();
            for (int i = 0; i < a.Length - 1; i++) if (a[i] == name) return a[i + 1];
            return null;
        }

        void Status(string s)
        {
            status = s;
            statusUntil = Time.unscaledTime + 6f;
            UnityEngine.Debug.Log("[PlumeFX viewer] " + s);
        }

        // ---------- simulation ----------
        void BuildScene()
        {
            if (sys != null) { sys.Dispose(); sys = null; }
            if (scene != null) scene.Destroy();
            scene = new PreviewScene();
            scene.padLevel = padLevel;
            scene.boosters = boosters;
            scene.nozD = nozD;
            scene.thrustK = thrustK;
            scene.accel = accel;
            scene.hold = hold;
            scene.burn = burn;
            scene.sunElevation = sunEl;
            scene.windL = new Vector3(2.5f, 0f, 1.2f).normalized * wind;
            scene.Build(standardMaterial, skyMaterial);
        }

        // From the start again, then on to the given time (the core is deterministic for a given seed)
        void Restart(float to)
        {
            if (sys != null) sys.Dispose();
            UnityEngine.Random.InitState(42);
            int ql; if (int.TryParse(Arg("-quality") ?? "", out ql)) Cfg.quality = ql;   // quality level 1-4 (3 = the settings as they are)
            Quality.Apply();
            SmokeType.Init();
            sys = new PlumeSystem(smokeShader, compositeShader, voxelShader, noise, cube);
            sys.AddCamera(cam);
            sys.bodyRadius = PreviewScene.R;
            sys.surfaceRadius = delegate (Vector3 local) { return PreviewScene.R + 0.6f; };
            sys.groundHit = scene.GroundHit;
            scene.ResetFlight();
            t = 0f;
            carry = 0f;
            Advance(to);
        }

        void Advance(float to)
        {
            to = Mathf.Clamp(to, 0f, Duration);
            while (t + DT * 0.5f < to) Step();
        }

        void Step()
        {
            float thrust = scene.Move(t, DT);
            sys.ut = t;
            scene.Emit(sys, t, thrust, DT);
            sys.EndEmit();
            sys.Simulate(DT, DT, scene.windL);
            t += DT;
        }

        void Changed(bool sceneChange)
        {
            if (sceneChange) sceneDirty = true; else simDirty = true;
            lastChange = Time.unscaledTime;
        }

        void Update()
        {
            fps = Mathf.Lerp(fps, 1f / Mathf.Max(Time.unscaledDeltaTime, 1e-4f), 0.05f);
            if (GUIUtility.keyboardControl == 0)
            {
                if (Input.GetKeyDown(KeyCode.Space)) playing = !playing;
                if (Input.GetKeyDown(KeyCode.R)) Restart(0f);
                if (Input.GetKeyDown(KeyCode.F)) ToggleFree();
                if (Input.GetKeyDown(KeyCode.H)) showPanel = !showPanel;
                if (Input.GetKeyDown(KeyCode.Tab)) { viewIndex = (viewIndex + 1) % PreviewScene.Views.Length; freeCam = false; }
            }
            // changes apply once the slider rests (re-simulating to the current time costs a moment)
            bool settled = Time.unscaledTime - lastChange > 0.25f && !Input.GetMouseButton(0);
            if (sceneDirty && settled) { sceneDirty = false; simDirty = false; BuildScene(); Restart(t); }
            else if (simDirty && settled) { simDirty = false; if (restartOnChange) Restart(t); }

            if (scrubTo >= 0f)
            {
                if (scrubTo < t) Restart(scrubTo); else Advance(scrubTo);
                carry = 0f;
                scrubTo = -1f;
            }
            if (playing)
            {
                carry += Time.unscaledDeltaTime * Speeds[speedIndex];
                int n = 0;
                while (carry >= DT && n < 25) { Step(); carry -= DT; n++; }
                if (n == 25) carry = 0f;
                if (t >= Duration) playing = false;
            }
            if (freeCam) OrbitInput();
        }

        // ---------- camera ----------
        void ToggleFree()
        {
            freeCam = !freeCam;
            if (!freeCam) return;
            orbitTarget = new Vector3(0f, Mathf.Clamp(scene.pos.y * 0.5f, 15f, 400f), 0f);
            Vector3 d = cam.transform.position - orbitTarget;
            orbitDist = Mathf.Max(d.magnitude, 10f);
            orbitYaw = Mathf.Atan2(-d.x, -d.z) * Mathf.Rad2Deg;
            orbitPitch = Mathf.Asin(Mathf.Clamp(d.y / orbitDist, -1f, 1f)) * Mathf.Rad2Deg;
        }

        bool MouseOverUi()
        {
            Vector2 m = Input.mousePosition;
            float y = Screen.height - m.y;
            if (y < TopH || y > Screen.height - BottomH) return true;
            if (!showPanel) return false;
            float x0 = panelLeft ? 8f : Screen.width - PanelW - 8f;
            return m.x >= x0 && m.x <= x0 + PanelW;
        }

        void OrbitInput()
        {
            if (Input.GetMouseButton(1))
            {
                orbitYaw += Input.GetAxis("Mouse X") * 3f;
                orbitPitch = Mathf.Clamp(orbitPitch - Input.GetAxis("Mouse Y") * 3f, -5f, 89f);
            }
            if (Input.GetMouseButton(2))
            {
                Quaternion q = Quaternion.Euler(orbitPitch, orbitYaw, 0f);
                orbitTarget -= (q * Vector3.right * Input.GetAxis("Mouse X") + q * Vector3.up * Input.GetAxis("Mouse Y")) * orbitDist * 0.01f;
            }
            if (!MouseOverUi() && Input.mouseScrollDelta.y != 0f) orbitDist = Mathf.Clamp(orbitDist * (1f - Input.mouseScrollDelta.y * 0.1f), 5f, 20000f);
        }

        void LateUpdate()
        {
            if (sys == null) return;
            cam.rect = refMode == 1 && refTex != null ? new Rect(0f, 0f, 0.5f, 1f) : new Rect(0f, 0f, 1f, 1f);
            if (freeCam)
            {
                PreviewScene.ConfigureCamera(cam, "free");
                cam.farClipPlane = 200000f;
                cam.transform.position = orbitTarget + Quaternion.Euler(orbitPitch, orbitYaw, 0f) * (Vector3.back * orbitDist);
                cam.transform.LookAt(orbitTarget);
            }
            else
            {
                string v = PreviewScene.Views[viewIndex];
                PreviewScene.ConfigureCamera(cam, v);
                scene.PlaceCamera(cam.transform, v);
            }
            sys.Render(scene.body, cam.transform.position, scene.SunW, t + carry);
        }

        // ---------- measuring ----------
        // Renders the current view off screen with and without the smoke (each render waits for the GPU) and compares
        IEnumerator Measure()
        {
            bool was = playing;
            playing = false;
            measureText = "measuring...";
            yield return null;
            yield return new WaitForEndOfFrame();
            int w = cam.pixelWidth, h = cam.pixelHeight;
            string ms = Arg("-measureSize");   // e.g. 2560x1440: measure at that size whatever the window is
            if (ms != null) { string[] p = ms.Split('x'); int.TryParse(p[0], out w); if (p.Length > 1) int.TryParse(p[1], out h); }
            RenderTexture rt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32);
            Texture2D px = new Texture2D(1, 1, TextureFormat.RGB24, false);
            cam.targetTexture = rt;
            // parts: rebuild (CPU) + bake (GPU), ray march + composite, shadow caster
            double with = TimeRenders(rt, px, true, true, true, true), without = TimeRenders(rt, px, false, false, false, false);
            double noBake = TimeRenders(rt, px, true, false, true, true), noMarch = TimeRenders(rt, px, true, true, false, true);
            double noShadow = TimeRenders(rt, px, true, true, true, false), with2 = TimeRenders(rt, px, true, true, true, true);
            double noRebuild = TimeRenders(rt, px, false, false, true, true);
            // CPU of rebuilding all volumes (assembling the elements, uniforms, dispatch calls), without rendering
            Stopwatch cw = Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) Rebuild();
            cw.Stop();
            double cpu = cw.Elapsed.TotalMilliseconds / 20.0;
            cam.targetTexture = null;
            RenderTexture.active = null;
            Destroy(rt);
            Destroy(px);
            double withAvg = (with + with2) * 0.5;
            measureText = string.Format(Inv, "{0}x{1}: scene without smoke {2:0.0} ms ({3:0} fps), with smoke {4:0.0} ms ({5:0} fps): the smoke costs {6:0.0} ms per frame ({7} volumes)",
                w, h, without, 1000.0 / without, withAvg, 1000.0 / withAvg, withAvg - without, sys.volumes.Count) + ", " + sys.GridStats()
                + string.Format(Inv, "; parts: bake {0:0.00} ms, ray march + composite {1:0.00} ms, shadow {2:0.00} ms, rebuild CPU {3:0.00} ms, draw only (no rebuild) {4:0.00} ms",
                withAvg - noBake, withAvg - noMarch, withAvg - noShadow, cpu, noRebuild - without);
            Status("Measured at t = " + t.ToString("0.0", Inv) + " s: " + measureText);
            playing = was;
        }

        double TimeRenders(RenderTexture rt, Texture2D px, bool rebuild, bool bake, bool march, bool shadow)
        {
            List<MeshRenderer> hidden = new List<MeshRenderer>();
            if (!shadow)
                foreach (Volume v in sys.volumes)
                    if (v.mr != null && v.mr.enabled) { v.mr.enabled = false; hidden.Add(v.mr); }
            sys.drawSmoke = march;
            sys.skipBake = !bake;
            for (int i = 0; i < 8; i++) { if (rebuild) Rebuild(); RenderOnce(rt, px); }
            Stopwatch sw = Stopwatch.StartNew();
            const int n = 40;
            for (int i = 0; i < n; i++) { if (rebuild) Rebuild(); RenderOnce(rt, px); }
            sw.Stop();
            sys.drawSmoke = true;
            sys.skipBake = false;
            foreach (MeshRenderer mr in hidden) mr.enabled = true;
            return sw.Elapsed.TotalMilliseconds / n;
        }

        // with the smoke: rebuild and bake every volume as in a frame of the running launch (CPU and GPU cost of the update)
        void Rebuild()
        {
            sys.forceAll = true;
            sys.Render(scene.body, cam.transform.position, scene.SunW, t + carry);
            sys.forceAll = false;
        }

        void RenderOnce(RenderTexture rt, Texture2D px)
        {
            cam.Render();
            RenderTexture.active = rt;
            px.ReadPixels(new Rect(0, 0, 1, 1), 0, 0);
            px.Apply();
        }

        // ---------- screenshots ----------
        IEnumerator Screenshot(string file)
        {
            hideUi = Array.IndexOf(Environment.GetCommandLineArgs(), "-ui") < 0;
            yield return new WaitForEndOfFrame();
            Texture2D tex = ScreenCapture.CaptureScreenshotAsTexture();
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllBytes(file, tex.EncodeToPNG());
            Destroy(tex);
            hideUi = false;
            Status("Screenshot " + file);
        }

        IEnumerator SelfCheck(string file)
        {
            string v = Arg("-view");
            if (v != null && Array.IndexOf(PreviewScene.Views, v) >= 0) viewIndex = Array.IndexOf(PreviewScene.Views, v);
            float at;
            Restart(float.TryParse(Arg("-time") ?? "8", NumberStyles.Float, Inv, out at) ? at : 8f);
            playing = false;
            for (int i = 0; i < 24; i++) yield return null;   // the temporal history settles
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-measure") >= 0) yield return StartCoroutine(Measure());
            yield return StartCoroutine(Screenshot(Path.GetFullPath(file)));
            UnityEngine.Debug.Log("[PlumeFX viewer] self check done: t = " + t.ToString("0.0", Inv) + " s, " + sys.volumes.Count + " volumes, " +
                                  settings.entries.Count + " settings from " + settingsPath + (measureText.Length > 0 ? ", " + measureText : ""));
            Application.Quit();
        }

        // ---------- reference photos ----------
        void ScanReferences()
        {
            refFiles.Clear();
            if (Directory.Exists(refDir))
                foreach (string f in Directory.GetFiles(refDir))
                {
                    string e = Path.GetExtension(f).ToLowerInvariant();
                    if (e == ".jpg" || e == ".jpeg" || e == ".png") refFiles.Add(f);
                }
            refFiles.Sort(StringComparer.OrdinalIgnoreCase);
            refIndex = Mathf.Clamp(refIndex, 0, Math.Max(0, refFiles.Count - 1));
            LoadReference();
        }

        void LoadReference()
        {
            if (refTex != null) Destroy(refTex);
            refTex = null;
            if (refFiles.Count == 0) return;
            refTex = new Texture2D(2, 2);
            if (!refTex.LoadImage(File.ReadAllBytes(refFiles[refIndex]))) { Destroy(refTex); refTex = null; }
        }

        // ---------- UI ----------
        void OnGUI()
        {
            if (tipStyle == null)
            {
                Texture2D bg = new Texture2D(1, 1);
                bg.SetPixel(0, 0, new Color(0.08f, 0.09f, 0.11f, 0.88f));
                bg.Apply();
                panelStyle = new GUIStyle(GUI.skin.box);
                panelStyle.normal.background = bg;
                tipStyle = new GUIStyle(GUI.skin.box) { wordWrap = true, alignment = TextAnchor.UpperLeft, fontSize = 12 };
                tipStyle.normal.background = bg;
                headStyle = new GUIStyle(GUI.skin.button) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Bold };
            }
            if (refTex != null && refMode == 1)
            {
                Rect r = new Rect(Screen.width * 0.5f, 0f, Screen.width * 0.5f, Screen.height);
                GUI.DrawTexture(r, Texture2D.blackTexture);
                GUI.DrawTexture(r, refTex, ScaleMode.ScaleToFit);
            }
            else if (refTex != null && refMode == 2)
            {
                GUI.color = new Color(1f, 1f, 1f, refAlpha);
                GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), refTex, ScaleMode.ScaleToFit);
                GUI.color = Color.white;
            }
            if (hideUi) return;
            TopBar();
            BottomBar();
            if (showPanel) Panel();
            if (!string.IsNullOrEmpty(GUI.tooltip))
            {
                Vector2 m = Event.current.mousePosition;
                float w = 360f, h = tipStyle.CalcHeight(new GUIContent(GUI.tooltip), w);
                GUI.Box(new Rect(Mathf.Clamp(m.x - w - 12f, 4f, Screen.width - w - 4f), Mathf.Min(m.y + 16f, Screen.height - h - 4f), w, h), GUI.tooltip, tipStyle);
            }
        }

        void TopBar()
        {
            GUILayout.BeginArea(new Rect(0f, 0f, Screen.width, TopH), GUI.skin.box);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(playing ? "Pause" : "Play", GUILayout.Width(60))) playing = !playing;
            if (GUILayout.Button(new GUIContent("Restart", "from ignition (R)"), GUILayout.Width(65))) Restart(0f);
            if (GUILayout.Button("<", GUILayout.Width(22))) speedIndex = Math.Max(0, speedIndex - 1);
            GUILayout.Label(Speeds[speedIndex].ToString("0.##", Inv) + "x", GUILayout.Width(40));
            if (GUILayout.Button(">", GUILayout.Width(22))) speedIndex = Math.Min(Speeds.Length - 1, speedIndex + 1);
            GUILayout.Label(string.Format(Inv, "t {0:0.0} s, {1:0} m", t, scene.pos.y), GUILayout.Width(110));
            GUILayout.Space(8);
            if (GUILayout.Button("<", GUILayout.Width(22))) { viewIndex = (viewIndex + PreviewScene.Views.Length - 1) % PreviewScene.Views.Length; freeCam = false; }
            GUILayout.Label(freeCam ? "free camera" : PreviewScene.Views[viewIndex], GUILayout.Width(85));
            if (GUILayout.Button(">", GUILayout.Width(22))) { viewIndex = (viewIndex + 1) % PreviewScene.Views.Length; freeCam = false; }
            if (GUILayout.Toggle(freeCam, new GUIContent("free", "orbit: right mouse button, pan: middle button, zoom: wheel (F)"), GUILayout.Width(50)) != freeCam) ToggleFree();
            GUILayout.Space(8);
            string[] modes = { "photo off", "beside", "over" };
            if (GUILayout.Button(new GUIContent(modes[refMode], "reference photo from " + refDir), GUILayout.Width(75)))
            {
                refMode = (refMode + 1) % 3;
                if (refMode != 0) ScanReferences();
            }
            if (refMode != 0)
            {
                if (GUILayout.Button("<", GUILayout.Width(22)) && refFiles.Count > 0) { refIndex = (refIndex + refFiles.Count - 1) % refFiles.Count; LoadReference(); }
                GUILayout.Label(refFiles.Count > 0 ? Path.GetFileNameWithoutExtension(refFiles[refIndex]) : "no photos in References/", GUILayout.Width(150));
                if (GUILayout.Button(">", GUILayout.Width(22)) && refFiles.Count > 0) { refIndex = (refIndex + 1) % refFiles.Count; LoadReference(); }
                if (refMode == 2) refAlpha = GUILayout.HorizontalSlider(refAlpha, 0f, 1f, GUILayout.Width(70));
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("Measure", "GPU cost of the smoke in this view"), GUILayout.Width(70))) StartCoroutine(Measure());
            if (GUILayout.Button(new GUIContent("Screenshot", shotDir), GUILayout.Width(80)))
                StartCoroutine(Screenshot(Path.Combine(shotDir, DateTime.Now.ToString("yyyyMMdd-HHmmss", Inv) + "_" + (freeCam ? "free" : PreviewScene.Views[viewIndex]) + ".png")));
            if (GUILayout.Button(new GUIContent("Panel", "show/hide the settings (H)"), GUILayout.Width(50))) showPanel = !showPanel;
            GUILayout.Label(fps.ToString("0", Inv) + " fps", GUILayout.Width(55));
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            if (Time.unscaledTime < statusUntil || measureText == "measuring...")
                GUI.Label(new Rect(10f, TopH + 4f, Screen.width - PanelW - 40f, 44f), status, tipStyle);
        }

        void BottomBar()
        {
            GUILayout.BeginArea(new Rect(0f, Screen.height - BottomH, Screen.width, BottomH), GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label("0 s", GUILayout.Width(28));
            float nt = GUILayout.HorizontalSlider(t, 0f, Duration);
            GUILayout.Label(Duration.ToString("0", Inv) + " s", GUILayout.Width(40));
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
            if (Mathf.Abs(nt - t) > DT * 2f) scrubTo = nt;
        }

        void Panel()
        {
            float x = panelLeft ? 8f : Screen.width - PanelW - 8f;
            GUILayout.BeginArea(new Rect(x, TopH + 4f, PanelW, Screen.height - TopH - BottomH - 8f), panelStyle);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Save", "write the values into " + settingsPath)))
            {
                int n = settings.Save();
                Status(n + " value(s) written to " + settingsPath);
            }
            if (GUILayout.Button(new GUIContent("Reload", "read " + settingsPath + " again")))
            {
                settings = ViewerSettings.Load(settingsPath);
                Restart(t);
                Status("Reloaded " + settingsPath);
            }
            if (GUILayout.Button(new GUIContent("Undo all", "back to the values in the file"))) { settings.ResetAll(); Restart(t); }
            restartOnChange = GUILayout.Toggle(restartOnChange, new GUIContent("re-simulate", "after a change the launch is simulated again up to the current time (otherwise only new smoke uses it)"));
            if (GUILayout.Button(panelLeft ? ">>" : "<<", GUILayout.Width(30))) panelLeft = !panelLeft;
            GUILayout.EndHorizontal();
            if (measureText.Length > 0) GUILayout.Label(measureText, tipStyle);
            scroll = GUILayout.BeginScrollView(scroll);

            if (Fold("Scene (viewer only)"))
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("launch pad", "the KSC launch pad as measured in game - level 1: flat, no flame trenches; level 2: 2.2 m high, trenches north, east and south; level 3: 4.7 m high, trenches north and south. flat: a plain round pad"), GUILayout.Width(130));
                int pl = GUILayout.Toolbar(padLevel, PreviewScene.PadNames, GUILayout.Width(185));
                if (pl != padLevel) { padLevel = pl; Changed(true); }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                GUILayout.Label("boosters", GUILayout.Width(130));
                int b = GUILayout.Toolbar(boosters == 1 ? 0 : 1, new[] { "1", "4" }, GUILayout.Width(185)) == 0 ? 1 : 4;
                if (b != boosters) { boosters = b; Changed(true); }
                GUILayout.EndHorizontal();
                nozD = SceneSlider("nozzle (m)", "nozzle exit diameter (Kickback 1.18 m, Thumper 1.18 m, Hammer 0.95 m)", nozD, 0.3f, 3f, true);
                thrustK = SceneSlider("thrust (kN)", "thrust per booster (Kickback ~670 kN)", thrustK, 50f, 2000f, false);
                accel = SceneSlider("acceleration", "thrust acceleration in m/s^2 (9.81 = hovering; the Learstar ~13.5)", accel, 5f, 40f, false);
                hold = SceneSlider("hold on pad (s)", "the rocket stays on the pad this long with the engines running", hold, 0f, 30f, false);
                burn = SceneSlider("burn time (s)", "how long the boosters burn", burn, 2f, 120f, false);
                wind = SceneSlider("wind (m/s)", "surface wind", wind, 0f, 15f, false);
                float s = SceneSlider("sun elevation", "degrees above the horizon", sunEl, 2f, 90f, false);
                if (s != sunEl) { sunEl = s; scene.SetSun(sunEl); }
            }
            string group = null;
            bool open = true;
            foreach (SettingEntry e in settings.entries)
            {
                if (e.key == "enabled" || e.key == "debugLog") continue;     // only for the game
                if (e.group != group) { group = e.group; open = Fold(group); }
                if (open) Row(e);
            }
            GUILayout.EndScrollView();
            GUILayout.EndArea();
        }

        bool Fold(string title)
        {
            bool isOpen = !folded.Contains(title);
            if (GUILayout.Button((isOpen ? "- " : "+ ") + title, headStyle, GUILayout.Width(PanelW - 40f)))
            {
                if (isOpen) folded.Add(title); else folded.Remove(title);
                isOpen = !isOpen;
            }
            return isOpen;
        }

        float SceneSlider(string label, string tip, float value, float min, float max, bool fine)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(label, tip), GUILayout.Width(130));
            float v = GUILayout.HorizontalSlider(value, min, max, GUILayout.Width(185));
            v = fine ? Mathf.Round(v * 100f) / 100f : Mathf.Round(v * 10f) / 10f;
            GUILayout.Label(v.ToString(fine ? "0.00" : "0.#", Inv), GUILayout.Width(55));
            GUILayout.EndHorizontal();
            if (v != value && label != "sun elevation") Changed(true);
            return v;
        }

        void Row(SettingEntry e)
        {
            object cur = e.Current, nv = cur;
            GUILayout.BeginHorizontal();
            Color c = GUI.color;
            if (e.Changed) GUI.color = new Color(1f, 0.82f, 0.35f);
            GUILayout.Label(new GUIContent(e.key, e.comment), GUILayout.Width(130));
            GUI.color = c;
            if (cur is bool)
            {
                nv = GUILayout.Toggle((bool)cur, "", GUILayout.Width(185));
                GUILayout.Label(ViewerSettings.Format(cur), GUILayout.Width(55));
            }
            else
            {
                float f = Convert.ToSingle(cur, Inv);
                float s = GUILayout.HorizontalSlider(f, e.min, e.max, GUILayout.Width(185));
                if (s != f) nv = cur is int ? (object)Mathf.RoundToInt(s) : (object)Nice(s, e.max - e.min);
                string shown = ViewerSettings.Format(cur);
                string buf;
                if (GUI.GetNameOfFocusedControl() == e.key && editText.TryGetValue(e.key, out buf)) shown = buf;
                GUI.SetNextControlName(e.key);
                string typed = GUILayout.TextField(shown, GUILayout.Width(55));
                if (typed != shown)
                {
                    editText[e.key] = typed;
                    float p;
                    if (float.TryParse(typed, NumberStyles.Float, Inv, out p)) nv = cur is int ? (object)Mathf.RoundToInt(p) : (object)p;
                }
            }
            if (e.Changed)
            {
                if (GUILayout.Button(new GUIContent("R", "back to " + ViewerSettings.Format(e.fileValue) + " (the file's value)"), GUILayout.Width(22))) nv = e.fileValue;
            }
            GUILayout.EndHorizontal();
            if (!Equals(nv, cur))
            {
                e.field.SetValue(null, nv);
                Changed(false);
            }
        }

        // three significant digits for slider values
        static float Nice(float v, float range)
        {
            int digits = Mathf.Clamp(2 - Mathf.FloorToInt(Mathf.Log10(Mathf.Max(range, 1e-6f))), 0, 6);
            return (float)Math.Round(v, digits);
        }

        void OnDestroy()
        {
            if (sys != null) sys.Dispose();
            if (scene != null) scene.Destroy();
        }
    }
}
