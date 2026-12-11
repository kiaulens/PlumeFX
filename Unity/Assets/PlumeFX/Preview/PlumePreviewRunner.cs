// PlumeFX - offline preview: simulates a rocket launch with the real core + shader and saves images/video frames.
// Called from the command line (Editor/PlumePreviewMenu.cs -> PlumePreviewRunner.Run).
// Output: <project>/Preview/shots/<view>_<time>.png and optionally <project>/Preview/frames/<view>_NNNN.png
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace PlumeFX
{
    public static class PlumePreviewRunner
    {
        static float FPS = 30f;

        class View { public string name; public Camera cam; }

        static float EnvFloat(string name, float fallback)
        {
            string s = Environment.GetEnvironmentVariable(name);
            float v;
            return !string.IsNullOrEmpty(s) && float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) ? v : fallback;
        }

        public static void Run(Shader shader, Shader composite, ComputeShader voxel, string outDir, float duration, float[] shotTimes, string videoView, int width, int height)
        {
            Directory.CreateDirectory(Path.Combine(outDir, "shots"));
            string framesDir = Path.Combine(outDir, "frames");
            if (!string.IsNullOrEmpty(videoView))
            {
                if (Directory.Exists(framesDir)) foreach (string f in Directory.GetFiles(framesDir, "*.png")) File.Delete(f);
                Directory.CreateDirectory(framesDir);
            }
            UnityEngine.Random.InitState(42);
            float dbg = 0f;
            string ed = Environment.GetEnvironmentVariable("PFX_DEBUG");
            if (!string.IsNullOrEmpty(ed)) float.TryParse(ed, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out dbg);
            Shader.SetGlobalFloat("_PFXDebug", dbg);
            Cfg.debugLog = true;
            // settings for comparisons (e.g. PFX_FLAMEBOOST=0 = short flame only)
            string efb = Environment.GetEnvironmentVariable("PFX_FLAMEBOOST");
            if (!string.IsNullOrEmpty(efb)) float.TryParse(efb, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out Cfg.flameBoost);
            string efr = Environment.GetEnvironmentVariable("PFX_FIRE");
            if (!string.IsNullOrEmpty(efr)) float.TryParse(efr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out Cfg.fire);
            // temporal accumulation: PFX_TEMPORAL=0 off; PFX_TSTEP, PFX_TAIR step factors, PFX_TWEIGHT share of the new frame
            if (Environment.GetEnvironmentVariable("PFX_TEMPORAL") == "0") Cfg.temporal = false;
            Cfg.flicker = EnvFloat("PFX_FLICKER", Cfg.flicker);
            Cfg.glow = EnvFloat("PFX_GLOW", Cfg.glow);
            FPS = EnvFloat("PFX_FPS", 30f);   // simulation and video frame rate (the game runs at 60-140 fps)
            PlumeSystem.TemporalStep = EnvFloat("PFX_TSTEP", PlumeSystem.TemporalStep);
            PlumeSystem.TemporalAirStep = EnvFloat("PFX_TAIR", PlumeSystem.TemporalAirStep);
            PlumeSystem.TemporalWeight = EnvFloat("PFX_TWEIGHT", PlumeSystem.TemporalWeight);
            Cfg.quality = (int)EnvFloat("PFX_QUALITY", Cfg.quality);   // quality level 1-4 (3 = Settings.cfg as it is)
            Quality.Apply();
            SmokeType.Init();

            // ---------- scene ----------
            // PFX_PAD=1..3: the KSC launch pad at that level as measured in game (0 = a plain round pad; PFX_TRENCH=1, the
            // older switch, is level 3); PFX_BOOST=4: four boosters (default one); PFX_SUNEL: sun elevation in degrees;
            // PFX_NOZD (m), PFX_THRUST (kN per booster), PFX_ACC (m/s^2), PFX_HOLD (s on the ground), PFX_BURN (burn time in s)
            PreviewScene scene = new PreviewScene();
            scene.padLevel = (int)EnvFloat("PFX_PAD", Environment.GetEnvironmentVariable("PFX_TRENCH") == "1" ? 3f : 0f);
            scene.boosters = (int)EnvFloat("PFX_BOOST", 1f);
            scene.boosterOff = EnvFloat("PFX_SPREAD", scene.boosterOff);
            scene.sunElevation = EnvFloat("PFX_SUNEL", scene.sunElevation);
            scene.nozD = EnvFloat("PFX_NOZD", scene.nozD);
            scene.thrustK = EnvFloat("PFX_THRUST", scene.thrustK);
            scene.accel = EnvFloat("PFX_ACC", scene.accel);
            scene.hold = EnvFloat("PFX_HOLD", scene.hold);
            scene.burn = EnvFloat("PFX_BURN", scene.burn);
            scene.Build(null, null);
            Transform bt = scene.body;
            Transform rt = scene.rocket;
            Vector3 sunW = scene.SunW;
            List<GameObject> junk = new List<GameObject>();

            // cameras
            List<View> views = new List<View>();
            foreach (string n in PreviewScene.Views)
            {
                GameObject cg = new GameObject("Cam_" + n); junk.Add(cg);
                Camera cam = cg.AddComponent<Camera>();
                cam.enabled = false;
                cam.clearFlags = CameraClearFlags.Skybox;
                cam.depthTextureMode = DepthTextureMode.Depth;
                cam.allowHDR = false;
                PreviewScene.ConfigureCamera(cam, n);
                views.Add(new View { name = n, cam = cam });
            }

            // ---------- core ----------
            GameObject tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
            Mesh cube = tmp.GetComponent<MeshFilter>().sharedMesh;
            UnityEngine.Object.DestroyImmediate(tmp.GetComponent<Collider>());
            tmp.GetComponent<Renderer>().enabled = false;
            junk.Add(tmp);
            Texture3D noise = PlumeSystem.MakeNoise(64);
            PlumeSystem sys = new PlumeSystem(shader, composite, voxel, noise, cube);
            foreach (View vw in views) sys.AddCamera(vw.cam);
            sys.bodyRadius = PreviewScene.R;
            sys.surfaceRadius = delegate (Vector3 local) { return PreviewScene.R + 0.6f; };
            sys.groundHit = scene.GroundHit;
            Vector3 windL = scene.windL;

            RenderTexture rtx = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            Texture2D read = new Texture2D(width, height, TextureFormat.RGB24, false);

            // ---------- trajectory ----------
            float dt = 1f / FPS;
            int frame = 0;
            int gaps = (int)EnvFloat("PFX_GAPS", 0f);
            if (Environment.GetEnvironmentVariable("PFX_NOHOLD") == "1") PlumeSystem.HoldFrames = 0;
            int nextShot = 0;
            float t = 0f;
            bool cloudLog = Environment.GetEnvironmentVariable("PFX_CLOUDLOG") == "1";
            float nextCloudLog = 0f;
            int lastVolCount = 0, lastPtCount = 0;
            float nextProf = 5f;
            System.Diagnostics.Stopwatch swGpu = new System.Diagnostics.Stopwatch();
            double gpuAcc = 0; int gpuN = 0; float nextGpuLog = 0f;
            float gpuWin = 5f;   // environment variable PFX_GPUWIN: measuring window in s
            string egw = Environment.GetEnvironmentVariable("PFX_GPUWIN");
            if (!string.IsNullOrEmpty(egw)) float.TryParse(egw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out gpuWin);
            System.Diagnostics.Stopwatch swSim = new System.Diagnostics.Stopwatch(), swRen = new System.Diagnostics.Stopwatch();
            int nRen = 0; double maxRen = 0;
            while (t <= duration + 1e-4f)
            {
                // move the rocket, then the input as in the plugin (the nozzles combined)
                float thrust = scene.Move(t, dt);
                // PFX_GAPS=n: in the first 3 s every n-th frame without emission (engines without thrust for a frame, as
                // seen in the game with other engine mods): the plume must be held, not started again
                sys.ut = t;
                // PFX_GAPEND=s: in the last s seconds of the burn every other frame without emission (thrust coming and going
                // at burnout, seen in game); the held near field must stay at the nozzles
                float gapEnd = EnvFloat("PFX_GAPEND", 0f);
                bool endGap = gapEnd > 0f && t > scene.burn - gapEnd && t < scene.burn && frame % 2 == 1;
                if (!endGap && (gaps <= 0 || t > 3f || frame % gaps != 1)) scene.Emit(sys, t, thrust, dt); else sys.BeginFrame();
                Vector3 pos = scene.pos;
                swSim.Start();
                sys.EndEmit();
                if (gapEnd > 0f && t > scene.burn - gapEnd - 1f && t < scene.burn + 0.5f)
                {
                    Vector3 eL; float vr;
                    if (sys.PlumeState("rocket/SRB", out eL, out vr))
                    {
                        Vector3 ps = Vector3.zero; foreach (Transform nz in scene.nozzles) ps += nz.position; ps /= scene.nozzles.Count;
                        Vector3 trueL = scene.body.InverseTransformPoint(ps);
                        Debug.Log("PLUMEFX_HOLD t=" + t.ToString("F3") + (endGap ? " gap" : " emit") + " v=" + vr.ToString("F0") + " vTrue=" + scene.vel.magnitude.ToString("F0") + " err=" + (eL - trueL).magnitude.ToString("F2"));
                    }
                }
                sys.Simulate(dt, dt, windL);
                swSim.Stop();

                // debugging: print the billows of the ground cloud (PFX_LOBES=10,30)
                string elb = Environment.GetEnvironmentVariable("PFX_LOBES");
                if (!string.IsNullOrEmpty(elb))
                    foreach (string ts in elb.Split(','))
                    {
                        float tl; if (!float.TryParse(ts, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out tl)) continue;
                        if (t + dt * 0.5f < tl || t - dt * 0.5f >= tl) continue;
                        foreach (Volume vv in sys.volumes)
                        {
                            if (vv.cloud == null) continue;
                            GroundCloud gg = vv.cloud;
                            Debug.Log("PLUMEFX_LOBES t=" + t.ToString("F1") + " R=" + gg.R.ToString("F1") + " rW=" + gg.rW.ToString("F1") + " gNoz=" + gg.gNoz.ToString("F1") + " S=" + gg.feedS.ToString("F2") + " n=" + gg.lobes.Count);
                            for (int li = 0; li < gg.lobes.Count; li++)
                            {
                                Lobe L = gg.lobes[li];
                                Vector3 dv = L.pos - gg.centerL;
                                float vz = Vector3.Dot(dv, gg.upL);
                                Debug.Log("PLUMEFX_LOBE " + li + " st" + L.stream + " #" + L.seq + (L.Streaming ? " STREAM" : "") + (L.into != null ? " MERGING" : "") + " r=" + L.r.ToString("F1") + " d=" + L.dens.ToString("F3") + " v=" + L.vel.magnitude.ToString("F0") + " age=" + L.age.ToString("F1") + " hz=" + (dv - gg.upL * vz).magnitude.ToString("F1") + " z=" + vz.ToString("F1") + " sq=" + L.squash.ToString("F2") + " lw=" + L.linkW.ToString("F2") + " prot=" + L.prot.ToString("F1") + " xz=" + L.pos.x.ToString("F0") + "," + L.pos.z.ToString("F0"));
                            }
                        }
                    }
                if (Environment.GetEnvironmentVariable("PFX_VOLLOG") == "1")
                    foreach (Volume vv in sys.volumes)
                        if (vv.cloud != null)
                            Debug.Log("PLUMEFX_VOL t=" + t.ToString("F3") + " grid=" + vv.nx + "x" + vv.ny + "x" + vv.nz + " box=" + vv.boxS.x.ToString("F0") + "," + vv.boxS.y.ToString("F0") + "," + vv.boxS.z.ToString("F0") + " rRefSm=" + vv.cloud.rRefSm.ToString("F2") + " rW=" + vv.cloud.rW.ToString("F2") + " extH=" + vv.cloud.extH.ToString("F1") + " extV=" + vv.cloud.extV.ToString("F1") + " pts=" + vv.pts.Count + " lobes=" + vv.cloud.lobes.Count);
                if (cloudLog && t >= nextCloudLog)
                {
                    nextCloudLog = t + 1f;
                    foreach (Volume vv in sys.volumes)
                    {
                        if (vv.cloud == null) continue;
                        GroundCloud gg = vv.cloud;
                        int nStr = 0, nCalm = 0, nAuf = 0; float rMax = 0f;
                        foreach (Lobe L in gg.lobes) { if (L.into != null) nAuf++; else if (L.Streaming) nStr++; else nCalm++; rMax = Mathf.Max(rMax, L.r); }
                        Debug.Log("PLUMEFX_CLOUD t=" + t.ToString("F0") + " n=" + gg.lobes.Count + " stream=" + nStr + " calm=" + nCalm + " merging=" + nAuf + " rW=" + gg.rW.ToString("F1") + " rMax=" + rMax.ToString("F1") + " R=" + gg.R.ToString("F0") + " S=" + gg.feedS.ToString("F2")
                            + " | /s: pile=" + gg.stPile + " redundant=" + gg.stRed + " refused=" + gg.stRefused + " undrawn=" + gg.stDropped + " removed=" + gg.stDied);
                        gg.stPile = gg.stRed = gg.stRefused = gg.stDropped = gg.stDied = 0;
                    }
                }
                int nPtsNow = 0; foreach (Volume vv in sys.volumes) nPtsNow += vv.pts.Count;
                if (nPtsNow > lastPtCount && Environment.GetEnvironmentVariable("PFX_PTLOG") == "1") Debug.Log("PLUMEFX_PT t=" + t.ToString("F3") + " frame=" + frame + " n=" + nPtsNow);
                lastPtCount = nPtsNow;
                if (sys.volumes.Count != lastVolCount) { Debug.Log("PLUMEFX_VOLS t=" + t.ToString("F2") + " n=" + sys.volumes.Count); lastVolCount = sys.volumes.Count; }
                // PFX_RENDERALL=<view>: render that view every frame as the game does (rebuilds, baking, recording the
                // command buffer) and log the main-thread cost per frame every 5 s (PLUMEFX_PROF) - CPU profiling
                string allView = Environment.GetEnvironmentVariable("PFX_RENDERALL");
                if (!string.IsNullOrEmpty(allView))
                {
                    View av = views.Find(delegate (View x) { return x.name == allView; });
                    if (av != null)
                    {
                        scene.PlaceCamera(av.cam.transform, av.name);
                        sys.Render(bt, av.cam.transform.position, sunW, t);
                        av.cam.targetTexture = rtx; av.cam.Render(); av.cam.targetTexture = null;
                    }
                }
                // (also while a video renders its view every frame)
                if (t >= nextProf && (!string.IsNullOrEmpty(allView) || !string.IsNullOrEmpty(videoView)))
                {
                    nextProf = t + 5f;
                    string st = sys.DebugState(); int bar = st.IndexOf(" | ");
                    Debug.Log("PLUMEFX_PROF t=" + t.ToString("F0") + " " + (bar > 0 ? st.Substring(0, bar) : st) + " | " + sys.ProfileState());
                }
                bool shot = nextShot < shotTimes.Length && t + dt * 0.5f >= shotTimes[nextShot];
                if (shot && Environment.GetEnvironmentVariable("PFX_SECLOG") == "1")
                    foreach (Volume vv in sys.volumes)
                    {
                        string ps = "";
                        foreach (Pt q in vv.pts) ps += " (" + (q.pos - scene.body.InverseTransformPoint(scene.pos)).magnitude.ToString("F0") + "m r=" + PlumeSystem.Radius(q, vv.growth).ToString("F0") + " age=" + q.age.ToString("F1") + ")";
                        Debug.Log("PLUMEFX_SEC id=" + vv.id + " open=" + vv.open + " host=" + vv.host + " fadeStart=" + vv.fadeStart + " fadeEnd=" + vv.fadeEnd + " vis=" + vv.visible + " drawable=" + vv.drawable + " prev=" + (vv.prevSec != null ? vv.prevSec.id : -1) + " next=" + (vv.nextSec != null ? vv.nextSec.id : -1) + " n=" + vv.pts.Count + ps);
                    }
                if (shot && Environment.GetEnvironmentVariable("PFX_ELEMLOG") == "1") PlumeSystem.DumpHost = true;
                if (shot) Debug.Log("PLUMEFX_SHOT t=" + t.ToString("F1") + " h=" + pos.y.ToString("F0") + " rho=" + (1.225f * Mathf.Exp(-pos.y / 5600f)).ToString("F3") + " | " + sys.DebugState());
                bool vid = !string.IsNullOrEmpty(videoView);
                string shotViews = Environment.GetEnvironmentVariable("PFX_SHOTVIEWS");   // only these views as stills (faster)
                if (shot || vid)
                {
                    foreach (View v in views)
                    {
                        bool wantShot = shot && (string.IsNullOrEmpty(shotViews) || ("," + shotViews + ",").Contains("," + v.name + ","));
                        bool wantVid = vid && ("," + videoView + ",").Contains("," + v.name + ",");
                        if (!wantShot && !wantVid) continue;
                        scene.PlaceCamera(v.cam.transform, v.name);
                        sys.forceAll = wantShot;   // still: bring all sections up to date
                        double t0 = swRen.Elapsed.TotalMilliseconds;
                        swRen.Start();
                        sys.Render(bt, v.cam.transform.position, sunW, t);
                        swRen.Stop();
                        if (!wantShot) { nRen++; maxRen = Math.Max(maxRen, swRen.Elapsed.TotalMilliseconds - t0); }
                        sys.forceAll = false;
                        v.cam.targetTexture = rtx;
                        // still: the temporal history starts again and averages a few frames of this moment
                        if (wantShot && Cfg.temporal) { sys.ResetHistory(v.cam); for (int k = 0; k < 12; k++) v.cam.Render(); }
                        swGpu.Reset(); swGpu.Start();
                        v.cam.Render();
                        RenderTexture.active = rtx;
                        read.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                        read.Apply();
                        swGpu.Stop();
                        if (wantVid)
                        {
                            gpuAcc += swGpu.Elapsed.TotalMilliseconds; gpuN++;
                            if (t >= nextGpuLog)
                            {
                                Debug.Log("PLUMEFX_GPU t=" + t.ToString("F0") + " h=" + pos.y.ToString("F0") + " rho=" + (1.225f * Mathf.Exp(-pos.y / 5600f)).ToString("F4") + " ms=" + (gpuAcc / Math.Max(gpuN, 1)).ToString("F1") + " vol=" + sys.volumes.Count);
                                gpuAcc = 0; gpuN = 0; nextGpuLog = t + gpuWin;
                            }
                        }
                        RenderTexture.active = null;
                        v.cam.targetTexture = null;
                        if (wantShot && Environment.GetEnvironmentVariable("PFX_GRIDDUMP") == "1")
                            foreach (Volume vv in sys.volumes)
                            {
                                if (!vv.host || vv.gA == null || vv.pts.Count < 3) continue;
                                var req = UnityEngine.Rendering.AsyncGPUReadback.Request(vv.gA, 0, 0, vv.nx, 0, vv.ny, 0, vv.nz);
                                req.WaitForCompletion();
                                if (req.hasError) { Debug.Log("PLUMEFX_GRID readback error"); break; }
                                Vector3 bmin = vv.boxC - vv.boxS * 0.5f;
                                int n = vv.pts.Count;
                                Pt pa = vv.pts[n - 2], pb = vv.pts[n - 1];
                                string gs = "PLUMEFX_GRID vol=" + vv.id + " grid=" + vv.nx + "x" + vv.ny + "x" + vv.nz + " from pt" + (n - 2) + " to head:";
                                for (int k = 0; k <= 20; k++)
                                {
                                    Vector3 q = Vector3.Lerp(pa.pos, pb.pos, k / 20f);
                                    Vector3 f = q - bmin;
                                    int ix = Mathf.Clamp((int)(f.x / vv.boxS.x * vv.nx), 0, vv.nx - 1), iy = Mathf.Clamp((int)(f.y / vv.boxS.y * vv.ny), 0, vv.ny - 1), iz = Mathf.Clamp((int)(f.z / vv.boxS.z * vv.nz), 0, vv.nz - 1);
                                    int z0 = iz * vv.ny * vv.nx;
                                    var data = req.GetData<ushort>(iz);
                                    int idx = (iy * vv.nx + ix) * 4;
                                    gs += " [" + k + ": s=" + Mathf.HalfToFloat(data[idx]).ToString("F2") + " d=" + Mathf.HalfToFloat(data[idx + 1]).ToString("F2") + "]";
                                }
                                Debug.Log(gs);
                            }
                        byte[] png = read.EncodeToPNG();
                        if (wantShot) File.WriteAllBytes(Path.Combine(outDir, Path.Combine("shots", v.name + "_" + shotTimes[nextShot].ToString("00.0").Replace(',', '.') + "s.png")), png);
                        if (wantVid) File.WriteAllBytes(Path.Combine(framesDir, v.name + "_" + frame.ToString("0000") + ".png"), png);
                    }
                    if (shot) nextShot++;
                }
                frame++;
                t += dt;
            }
            int vols = sys.volumes.Count, pts = 0;
            foreach (Volume v in sys.volumes) pts += v.pts.Count;
            Debug.Log("PLUMEFX_PREVIEW_DONE frames=" + frame + " volumes=" + vols + " points=" + pts + " rocketAlt=" + scene.pos.y.ToString("F0")
                + " sim=" + (swSim.Elapsed.TotalMilliseconds / Math.Max(frame, 1)).ToString("F3") + "ms/frame render=" + (nRen > 0 ? (swRen.Elapsed.TotalMilliseconds / nRen).ToString("F3") : "-") + "ms (max " + maxRen.ToString("F2") + ")");

            sys.Dispose();
            scene.Destroy();
            foreach (GameObject g in junk) if (g != null) UnityEngine.Object.DestroyImmediate(g);
            UnityEngine.Object.DestroyImmediate(rtx);
        }
    }
}
