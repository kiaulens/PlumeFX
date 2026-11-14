// PlumeFX - the preview scene, shared by the batch preview (PlumePreviewRunner) and the interactive viewer (PlumeViewer):
// ground, launch pad (optionally the measured KSC pad with flame trenches), sun, a rocket with one or four boosters, its
// trajectory, the plume input per step (as the plugin builds it) and the named camera views.
using System.Collections.Generic;
using UnityEngine;

namespace PlumeFX
{
    internal class PreviewScene
    {
        public const float R = 600000f;          // Kerbin radius
        // trenchMode: launch pad like the KSC (measured in game, log line "Ground cloud created"): the jet hits the pad 11.3 m
        // below the nozzles (the rocket stands on a mount that the ground probe does not see). The pad lies 4.8 m above
        // the terrain (along up to 15 m, across from -15 to +22 m, then a slope up to +60 m), the trench exits lie 11.5 m
        // north and south (+-Z) at pad height
        public const float PadTop = 4.8f;
        public const float MountTop = 15.4f;     // launch mount (visual only): the nozzles 11.3 m above the pad
        public static readonly string[] Views = { "side", "chase", "top", "below", "near", "padclose", "nozzle", "far", "orbit", "spectator",
                                                  "trench", "wide", "shadow", "front", "behind", "launch", "behindhigh" };

        // settings: the runner takes them from its PFX_* environment variables, the viewer from its panel
        public bool trenchMode;
        public int boosters = 1;
        public float nozD = 0.95f;               // nozzle exit (bell 1.0 m), measured from the part geometry in game
        public float thrustK = 250f;             // kN per booster
        public float accel = 21f;                // thrust acceleration m/s^2 (e.g. 11.5 = slow launch, TWR ~1.2)
        public float hold;                       // the rocket stays on the ground this long (too little thrust), engines running
        public float burn = 60f;                 // burn time in s
        public float sunElevation = 38f;         // degrees (e.g. 80 = almost vertical)
        public Vector3 windL = new Vector3(2.5f, 0f, 1.2f);

        public Transform body, rocket;
        public Light sun;
        public readonly List<Transform> nozzles = new List<Transform>();
        public Vector3 pos, vel;
        public float pitch;                      // degrees, pitch towards +X
        float baseY;
        readonly List<GameObject> junk = new List<GameObject>();

        public Vector3 SunW { get { return -sun.transform.forward; } }

        public float PadHeight(float x, float z)
        {
            if (!trenchMode) return 0.6f;
            if (Mathf.Abs(z) > 15f) return 0f;
            if (x >= -15f && x <= 22f) return PadTop;
            if (x > 22f && x < 60f) return PadTop * (1f - (x - 22f) / 38f);
            return 0f;
        }

        void AddBox(Material m, Vector3 c, Vector3 size)
        {
            GameObject bx = GameObject.CreatePrimitive(PrimitiveType.Cube); junk.Add(bx);
            bx.transform.position = c;
            bx.transform.localScale = size;
            bx.GetComponent<Renderer>().sharedMaterial = m;
        }

        static Material Colored(Material template, Color color, float gloss)
        {
            Material m = template != null ? new Material(template) : new Material(Shader.Find("Standard"));
            m.color = color;
            m.SetFloat("_Glossiness", gloss);
            return m;
        }

        // standard: a material with the Standard shader (null: Shader.Find, which works in the editor); sky: a procedural
        // skybox material (null: Shader.Find)
        public void Build(Material standard, Material sky)
        {
            QualitySettings.shadows = ShadowQuality.All;
            QualitySettings.shadowResolution = ShadowResolution.VeryHigh;
            QualitySettings.shadowDistance = 2500f;
            QualitySettings.shadowCascades = 4;
            QualitySettings.antiAliasing = 0;
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.55f, 0.65f, 0.8f);
            RenderSettings.ambientEquatorColor = new Color(0.5f, 0.55f, 0.55f);
            RenderSettings.ambientGroundColor = new Color(0.25f, 0.3f, 0.2f);
            if (sky == null)
            {
                Shader skyShader = Shader.Find("Skybox/Procedural");
                if (skyShader != null) sky = new Material(skyShader);
            }
            if (sky != null) { sky.SetFloat("_AtmosphereThickness", 0.9f); RenderSettings.skybox = sky; }

            GameObject bodyGo = new GameObject("Body"); junk.Add(bodyGo);
            bodyGo.transform.position = new Vector3(0f, -R, 0f);
            body = bodyGo.transform;

            GameObject sunGo = new GameObject("Sun"); junk.Add(sunGo);
            sun = sunGo.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = 1.15f;
            sun.color = new Color(1f, 0.96f, 0.9f);
            sun.shadows = LightShadows.Soft;
            sun.shadowStrength = 0.85f;
            SetSun(sunElevation);

            Material grass = Colored(standard, new Color(0.33f, 0.45f, 0.2f), 0.05f);
            Material concrete = Colored(standard, new Color(0.6f, 0.6f, 0.6f), 0.1f);
            Material metal = Colored(standard, new Color(0.78f, 0.78f, 0.78f), 0.4f);
            Material dark = Colored(standard, new Color(0.15f, 0.15f, 0.15f), 0.5f);

            GameObject ground = GameObject.CreatePrimitive(PrimitiveType.Plane); junk.Add(ground);
            ground.transform.localScale = new Vector3(3000f, 1f, 3000f);
            ground.GetComponent<Renderer>().sharedMaterial = grass;
            if (trenchMode)
            {
                AddBox(concrete, new Vector3(3.5f, PadTop * 0.5f, 0f), new Vector3(37f, PadTop, 30f));                    // pad
                GameObject sl = GameObject.CreatePrimitive(PrimitiveType.Cube); junk.Add(sl);                                // slope
                float ang = Mathf.Atan2(PadTop, 38f);
                sl.transform.position = new Vector3(41f + 0.3f * Mathf.Sin(ang), PadTop * 0.5f - 0.3f * Mathf.Cos(ang), 0f);
                sl.transform.rotation = Quaternion.Euler(0f, 0f, -ang * Mathf.Rad2Deg);
                sl.transform.localScale = new Vector3(Mathf.Sqrt(38f * 38f + PadTop * PadTop), 0.6f, 30f);
                sl.GetComponent<Renderer>().sharedMaterial = concrete;
                AddBox(dark, new Vector3(0f, (PadTop + MountTop) * 0.5f, 0f), new Vector3(7f, MountTop - PadTop, 7f));   // launch mount
            }
            else
            {
                GameObject pad = GameObject.CreatePrimitive(PrimitiveType.Cylinder); junk.Add(pad);
                pad.transform.localScale = new Vector3(60f, 0.6f, 60f);
                pad.transform.position = new Vector3(0f, 0.6f, 0f);
                pad.GetComponent<Renderer>().sharedMaterial = concrete;
            }
            // a few reference objects (water tower / tanks)
            for (int i = 0; i < 3; i++)
            {
                GameObject tw = GameObject.CreatePrimitive(PrimitiveType.Cylinder); junk.Add(tw);
                tw.transform.localScale = new Vector3(3f, 9f, 3f);
                tw.transform.position = new Vector3((trenchMode ? 62f : 40f) + i * 9f, 9f, 35f - i * 30f);
                tw.GetComponent<Renderer>().sharedMaterial = metal;
            }

            // rocket: core stage + boosters (one central booster, or four around the core as in the in-game test)
            GameObject rocketGo = new GameObject("Rocket"); junk.Add(rocketGo);
            rocket = rocketGo.transform;
            GameObject core = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            core.transform.SetParent(rocket, false); core.transform.localScale = new Vector3(2.5f, 8f, 2.5f); core.transform.localPosition = new Vector3(0f, 9f, 0f);
            core.GetComponent<Renderer>().sharedMaterial = metal;
            nozzles.Clear();
            for (int i = 0; i < boosters; i++)
            {
                float a = i * Mathf.PI * 0.5f + Mathf.PI * 0.25f;
                Vector3 off = boosters == 1 ? Vector3.zero : new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * 1.95f;
                GameObject b = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                b.transform.SetParent(rocket, false); b.transform.localScale = new Vector3(1.3f, boosters == 1 ? 7f : 4.5f, 1.3f); b.transform.localPosition = off + new Vector3(0f, boosters == 1 ? 8f : 5.5f, 0f);
                if (boosters == 1) core.SetActive(false);
                b.GetComponent<Renderer>().sharedMaterial = metal;
                GameObject nz = new GameObject("Nozzle" + i);
                nz.transform.SetParent(rocket, false); nz.transform.localPosition = off + new Vector3(0f, 0.5f, 0f);   // nozzle exit = lower edge of the bell
                nz.transform.localRotation = Quaternion.LookRotation(Vector3.down);
                nozzles.Add(nz.transform);
                GameObject bell = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                bell.transform.SetParent(rocket, false); bell.transform.localScale = new Vector3(1.0f, 0.4f, 1.0f); bell.transform.localPosition = off + new Vector3(0f, 0.9f, 0f);
                bell.GetComponent<Renderer>().sharedMaterial = dark;
            }
            foreach (Collider c in rocket.GetComponentsInChildren<Collider>()) Object.DestroyImmediate(c);
            ResetFlight();
        }

        public void SetSun(float elevation)
        {
            sunElevation = elevation;
            sun.transform.rotation = Quaternion.Euler(elevation, 140f, 0f);
        }

        public void ResetFlight()
        {
            baseY = trenchMode ? MountTop + 0.2f : 1.2f;
            pos = new Vector3(0f, baseY, 0f);
            vel = Vector3.zero;
            pitch = 0f;
            rocket.rotation = Quaternion.identity;
            rocket.position = pos;
        }

        // The ground the jet hits: the pad, or the height field of the KSC pad
        public bool GroundHit(Vector3 from, Vector3 dir, float range, out Vector3 hit, out float dist)
        {
            hit = Vector3.zero; dist = 0f;
            if (dir.y >= -0.05f) return false;
            if (!trenchMode)
            {
                if (from.y <= 0f) return false;
                float d = (from.y - 0.6f) / -dir.y;
                if (d > range) return false;
                hit = from + dir * d; dist = d; return true;
            }
            // sample the height field (from just above the pad, 0.25 m steps), then refine
            float t0 = from.y > PadTop + 1f ? (from.y - PadTop - 1f) / -dir.y : 0f;
            float prev = t0;
            for (float tt = t0; tt <= range; tt += 0.25f)
            {
                Vector3 q = from + dir * tt;
                if (q.y <= PadHeight(q.x, q.z))
                {
                    float a0 = prev, a1 = tt;
                    for (int k = 0; k < 8; k++) { float tm = (a0 + a1) * 0.5f; Vector3 qm = from + dir * tm; if (qm.y <= PadHeight(qm.x, qm.z)) a1 = tm; else a0 = tm; }
                    hit = from + dir * a1; dist = a1; return true;
                }
                prev = tt;
            }
            return false;
        }

        // The rocket at time t (start of the step): ramps up briefly on the ground, then accelerates, pitches over slowly
        // from 8 s. Returns the thrust (0..1).
        public float Move(float t, float dt)
        {
            float thrust = Mathf.Clamp01(t / 0.6f);
            if (t > 8f) pitch = Mathf.Min(45f, (t - 8f) * 2.2f);
            rocket.rotation = Quaternion.Euler(0f, 0f, -pitch);
            Vector3 upR = rocket.up;
            if (t > Mathf.Max(0.8f, hold)) vel += (upR * accel - Vector3.up * 9.81f) * dt;
            pos += vel * dt;
            if (pos.y < baseY) { pos.y = baseY; if (vel.y < 0f) vel.y = 0f; }
            rocket.position = pos;
            return thrust;
        }

        // The plume input as the plugin builds it (the nozzles combined), emitted while the boosters burn
        public void Emit(PlumeSystem sys, float t, float thrust, float dt)
        {
            sys.BeginFrame();
            if (t >= burn) return;
            PlumeInput pin = new PlumeInput();
            pin.type = SmokeType.SRB;
            float d = nozD;
            Vector3 posSum = Vector3.zero, dirSum = Vector3.zero;
            foreach (Transform nz in nozzles) { posSum += nz.position; dirSum += nz.forward; }
            pin.emitW = posSum / nozzles.Count;
            pin.dir = dirSum.normalized;
            pin.thr = thrust;
            pin.dEff = Mathf.Sqrt(d * d * nozzles.Count);
            pin.dMax = d;
            float spread = 0f;
            foreach (Transform nz in nozzles) spread = Mathf.Max(spread, Vector3.ProjectOnPlane(nz.position - pin.emitW, pin.dir).magnitude);
            pin.spread = spread;
            foreach (Transform nz in nozzles) { pin.nozW.Add(nz.position); pin.nozD.Add(d); }
            if (trenchMode) { pin.trenchW.Add(new Vector3(0f, PadTop - 0.3f, 11.5f)); pin.trenchW.Add(new Vector3(0f, PadTop - 0.3f, -11.5f)); }
            pin.tTot = thrustK * nozzles.Count;
            pin.rho = 1.225f * Mathf.Exp(-pos.y / 5600f);
            pin.hGround = pos.y;
            sys.EmitPlume("rocket/SRB", pin, body, dt);
        }

        public static void ConfigureCamera(Camera cam, string view)
        {
            cam.fieldOfView = 55f;
            cam.nearClipPlane = 0.5f;
            cam.farClipPlane = 60000f;
            if (view == "orbit") { cam.nearClipPlane = 50f; cam.farClipPlane = 2000000f; cam.fieldOfView = 30f; }
            if (view == "far") { cam.nearClipPlane = 5f; cam.farClipPlane = 200000f; }
        }

        public void PlaceCamera(Transform c, string view)
        {
            Transform rt = rocket;
            Vector3 rpos = pos;
            switch (view)
            {
                case "side":        // from the side, shows pad + column
                    {
                        float ry = Mathf.Min(rpos.y, 900f);
                        float h = Mathf.Max(ry * 0.45f, 12f);
                        Vector3 look = new Vector3(Mathf.Min(rpos.x, 600f) * 0.5f, h, 0f);
                        float dist = 140f + ry * 0.9f;
                        c.position = look + new Vector3(-0.35f, 0.08f, -1f).normalized * dist;
                        c.LookAt(look);
                        break;
                    }
                case "chase":       // KSP chase camera: diagonally above the rocket, looking down along it
                    c.position = rpos + rt.up * 22f + new Vector3(-26f, 6f, -30f);
                    c.LookAt(rpos - rt.up * 25f);
                    break;
                case "top":         // looking down onto the pad
                    c.position = new Vector3(-50f, 170f, -110f);
                    c.LookAt(new Vector3(0f, 0f, 0f));
                    break;
                case "near":        // close beside the nozzles: transition jet -> cloud
                    {
                        Vector3 side = Vector3.Cross(rt.up, Vector3.forward).normalized;
                        c.position = rpos - rt.up * 22f - side * 30f + Vector3.forward * -45f;
                        c.LookAt(rpos - rt.up * 22f);
                        break;
                    }
                case "nozzle":      // very close beside the nozzle: jet and transition in detail
                    {
                        Vector3 side = Vector3.Cross(rt.up, Vector3.forward).normalized;
                        Vector3 look = rpos + rt.up * 0.5f - rt.up * 5f;
                        c.position = look - side * 4f + Vector3.forward * -15f + rt.up * 1.5f;
                        c.LookAt(look);
                        break;
                    }
                case "far":         // 7 km to the side: the whole trail over minutes (spreading, twisting, dissolving)
                    c.position = new Vector3(-2000f, 1500f, -7000f);
                    c.LookAt(new Vector3(3000f, 4500f, 0f));
                    break;
                case "orbit":       // from 85 km altitude down onto the launch site
                    c.position = new Vector3(-90000f, 85000f, -60000f);
                    c.LookAt(new Vector3(6000f, 6000f, 0f));
                    break;
                case "spectator":   // spectator 130 m from the launch site: ground cloud
                    c.position = new Vector3(-115f, 10f, -60f);
                    c.LookAt(new Vector3(0f, 14f, 0f));
                    break;
                case "padclose":    // close to the pad: launch and jet on the ground
                    {
                        float y0 = trenchMode ? PadTop : 0f;
                        c.position = new Vector3(-22f, 5f + y0, -26f);
                        c.LookAt(new Vector3(0f, Mathf.Min(rpos.y - y0, 30f) * 0.6f + 3f + y0, 0f));
                        break;
                    }
                case "front":       // 300 m in front of the pad, across the trenches, slightly raised
                    c.position = new Vector3(-300f, 55f, 0f);
                    c.LookAt(new Vector3(0f, 15f, 0f));
                    break;
                case "behindhigh":  // behind the pad, raised (~330 m, 120 m high), trenches left/right
                    c.position = new Vector3(-330f, 120f, 20f);
                    c.LookAt(new Vector3(0f, 30f + Mathf.Min(rpos.y, 300f) * 0.25f, 0f));
                    break;
                case "launch":      // ~180 m diagonally in front of the pad, trenches left/right
                    c.position = new Vector3(-250f, 58f, -70f);
                    c.LookAt(new Vector3(0f, 20f, 0f));
                    break;
                case "behind":      // behind and above the pad, follows the rocket (column at the engine)
                    c.position = new Vector3(-180f, 90f + Mathf.Min(rpos.y, 400f) * 0.5f, -60f);
                    c.LookAt(new Vector3(0f, Mathf.Min(rpos.y, 400f) * 0.8f, 0f));
                    break;
                case "shadow":      // straight down: ground cloud and its shadow (sun from the north-west, shadow to the south-east)
                    c.position = new Vector3(90f, 650f, -90f);
                    c.LookAt(new Vector3(90f, 0f, -89.9f));
                    break;
                case "wide":        // 450 m away, across the trenches: the whole ground cloud
                    c.position = new Vector3(-430f, 35f, -140f);
                    c.LookAt(new Vector3(0f, 40f, 0f));
                    break;
                case "trench":      // from the side onto a trench exit (south): smoke shoots out and towers up
                    c.position = new Vector3(-70f, 9f, -125f);
                    c.LookAt(new Vector3(0f, 10f, -50f));
                    break;
                case "below":       // from the ground up to the rocket
                    c.position = new Vector3(-90f, 4f, -120f);
                    c.LookAt(rpos - rt.up * 10f);
                    break;
            }
        }

        public void Destroy()
        {
            foreach (GameObject g in junk)
            {
                if (g == null) continue;
                if (Application.isPlaying) Object.Destroy(g); else Object.DestroyImmediate(g);
            }
            junk.Clear();
        }
    }
}
