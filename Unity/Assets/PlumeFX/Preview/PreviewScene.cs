// PlumeFX - the preview scene, shared by the batch preview (PlumePreviewRunner) and the interactive viewer (PlumeViewer):
// ground, launch pad (a plain round pad or the KSC launch pad at level 1-3 as measured in game), sun, a rocket with one or
// four boosters, its trajectory, the plume input per step (as the plugin builds it) and the named camera views.
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace PlumeFX
{
    internal class PreviewScene
    {
        public const float R = 600000f;          // Kerbin radius
        // On a KSC pad the nozzles of the in-game test rocket (Learstar A1) are 11.3 m above the deck it stands on (the
        // jet hits the deck that far below; the rocket hangs in its clamps, drawn as a dark mount)
        public const float NozzleAbovePad = 11.3f;
        public static readonly string[] PadNames = { "flat", "KSC 1", "KSC 2", "KSC 3" };
        public static readonly string[] Views = { "side", "chase", "top", "below", "near", "padclose", "nozzle", "far", "orbit", "spectator",
                                                  "trench", "wide", "shadow", "front", "behind", "launch", "behindhigh", "high" };

        // settings: the runner takes them from its PFX_* environment variables, the viewer from its panel
        // padLevel 0: a round pad 0.6 m high on flat ground. 1-3: the KSC launch pad at that level, as measured in game
        // (KSPTestHarness survey, converted by Tools/pad_import.py into Resources/PlumeFXPads/ksc_L<level>.bytes): height
        // field on a 1 m grid (x east, z north) and KSP's flame-trench smoke emitters - level 1 has no trenches, level 2
        // exits north, east and south (two emitters each north and south), level 3 north and south.
        public int padLevel;
        public int boosters = 1;
        public float boosterOff = 1.95f;         // distance of the four boosters from the axis (m)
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

        class Pad
        {
            public int half, n;
            public float step, deck, maxH;
            public float[] h;
            public byte[] surface;
            public readonly List<Vector3> emitters = new List<Vector3>();
        }
        Pad pad;

        // height of the deck under the rocket above the terrain
        public float DeckTop { get { return pad != null ? pad.deck : 0.6f; } }

        static Pad LoadPad(int level)
        {
            TextAsset ta = Resources.Load<TextAsset>("PlumeFXPads/ksc_L" + level);
            if (ta == null) { Debug.LogError("PlumeFX preview: pad file PlumeFXPads/ksc_L" + level + " missing"); return null; }
            using (BinaryReader r = new BinaryReader(new MemoryStream(ta.bytes)))
            {
                if (new string(r.ReadChars(8)) != "PFXPAD01") { Debug.LogError("PlumeFX preview: not a pad file"); return null; }
                Pad p = new Pad();
                p.half = r.ReadInt32();
                p.step = r.ReadSingle();
                p.deck = r.ReadSingle();
                int ne = r.ReadInt32();
                for (int i = 0; i < ne; i++) p.emitters.Add(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()));
                p.n = 2 * p.half + 1;
                p.h = new float[p.n * p.n];
                for (int i = 0; i < p.h.Length; i++) { p.h[i] = r.ReadInt16() * 0.01f; p.maxH = Mathf.Max(p.maxH, p.h[i]); }
                p.surface = r.ReadBytes(p.n * p.n);
                return p;
            }
        }

        // ground height at (x, z): the pad's height field (bilinear), else the plain pad / flat terrain
        public float PadHeight(float x, float z)
        {
            if (pad == null) return 0.6f;
            float gx = x / pad.step + pad.half, gz = z / pad.step + pad.half;
            if (gx < 0f || gz < 0f || gx >= pad.n - 1 || gz >= pad.n - 1) return 0f;
            int ix = (int)gx, iz = (int)gz;
            float fx = gx - ix, fz = gz - iz;
            int i = iz * pad.n + ix;
            float a = Mathf.Lerp(pad.h[i], pad.h[i + 1], fx), b = Mathf.Lerp(pad.h[i + pad.n], pad.h[i + pad.n + 1], fx);
            return Mathf.Lerp(a, b, fz);
        }

        // the height field as a mesh, grass and concrete from a small texture
        GameObject PadMesh(Material template)
        {
            int n = pad.n;
            Vector3[] v = new Vector3[n * n];
            Vector2[] uv = new Vector2[n * n];
            for (int iz = 0; iz < n; iz++)
                for (int ix = 0; ix < n; ix++)
                {
                    int i = iz * n + ix;
                    v[i] = new Vector3((ix - pad.half) * pad.step, pad.h[i], (iz - pad.half) * pad.step);
                    uv[i] = new Vector2((ix + 0.5f) / n, (iz + 0.5f) / n);
                }
            int[] tri = new int[(n - 1) * (n - 1) * 6];
            int k = 0;
            for (int iz = 0; iz < n - 1; iz++)
                for (int ix = 0; ix < n - 1; ix++)
                {
                    int i = iz * n + ix;
                    tri[k++] = i; tri[k++] = i + n; tri[k++] = i + 1;
                    tri[k++] = i + 1; tri[k++] = i + n; tri[k++] = i + n + 1;
                }
            Mesh mesh = new Mesh();
            mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.vertices = v; mesh.uv = uv; mesh.triangles = tri;
            mesh.RecalculateNormals();
            Texture2D tex = new Texture2D(n, n, TextureFormat.RGB24, false);
            tex.wrapMode = TextureWrapMode.Clamp;
            Color grassC = new Color(0.33f, 0.45f, 0.2f), concreteC = new Color(0.6f, 0.6f, 0.6f);
            Color[] px = new Color[n * n];
            for (int i = 0; i < px.Length; i++) px[i] = pad.surface[i] != 0 ? concreteC : grassC;
            tex.SetPixels(px); tex.Apply();
            Material m = template != null ? new Material(template) : new Material(Shader.Find("Standard"));
            m.color = Color.white;
            m.mainTexture = tex;
            m.SetFloat("_Glossiness", 0.08f);
            GameObject go = new GameObject("Pad KSC " + padLevel); junk.Add(go);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = m;
            go.transform.position = new Vector3(0f, 0.01f, 0f);   // just above the ground plane at the patch edge
            return go;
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
            pad = padLevel >= 1 && padLevel <= 3 ? LoadPad(padLevel) : null;
            if (pad != null)
            {
                PadMesh(standard);
                float top = pad.deck + NozzleAbovePad - 0.5f;
                AddBox(dark, new Vector3(0f, (pad.deck + top) * 0.5f, 0f), new Vector3(7f, top - pad.deck, 7f));   // the rocket's clamps (visual only)
            }
            else
            {
                GameObject disc = GameObject.CreatePrimitive(PrimitiveType.Cylinder); junk.Add(disc);
                disc.transform.localScale = new Vector3(60f, 0.6f, 60f);
                disc.transform.position = new Vector3(0f, 0.6f, 0f);
                disc.GetComponent<Renderer>().sharedMaterial = concrete;
                // a few reference objects (water tower / tanks)
                for (int i = 0; i < 3; i++)
                {
                    GameObject tw = GameObject.CreatePrimitive(PrimitiveType.Cylinder); junk.Add(tw);
                    tw.transform.localScale = new Vector3(3f, 9f, 3f);
                    tw.transform.position = new Vector3(40f + i * 9f, 9f, 35f - i * 30f);
                    tw.GetComponent<Renderer>().sharedMaterial = metal;
                }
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
                Vector3 off = boosters == 1 ? Vector3.zero : new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)) * boosterOff;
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
            baseY = pad != null ? pad.deck + NozzleAbovePad - 0.5f : 1.2f;   // the nozzle exits 0.5 m above the rocket's base
            pos = new Vector3(0f, baseY, 0f);
            vel = Vector3.zero;
            pitch = 0f;
            rocket.rotation = Quaternion.identity;
            rocket.position = pos;
        }

        // The ground the jet hits: the plain pad, or the height field of the KSC pad
        public bool GroundHit(Vector3 from, Vector3 dir, float range, out Vector3 hit, out float dist)
        {
            hit = Vector3.zero; dist = 0f;
            if (dir.y >= -0.05f) return false;
            if (pad == null)
            {
                if (from.y <= 0f) return false;
                float d = (from.y - 0.6f) / -dir.y;
                if (d > range) return false;
                hit = from + dir * d; dist = d; return true;
            }
            if (dir.y < -0.9999f)
            {
                // straight down (the cloud's ground probes): read the height field
                float hy = PadHeight(from.x, from.z);
                if (from.y < hy || from.y - hy > range) return false;
                dist = from.y - hy; hit = new Vector3(from.x, hy, from.z); return true;
            }
            // sample the height field (from just above its highest point, 0.25 m steps), then refine
            float t0 = from.y > pad.maxH + 1f ? (from.y - pad.maxH - 1f) / -dir.y : 0f;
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
            if (pad != null) pin.trenchW.AddRange(pad.emitters);   // KSP's trench smoke emitters, as the plugin gets them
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
                        float y0 = DeckTop;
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
                case "high":        // from the side onto the rocket in flight, slightly below: flame -> jet -> column (at altitude)
                    {
                        Vector3 side = Vector3.Cross(rt.up, Vector3.forward).normalized;
                        Vector3 look = rpos - rt.up * 45f;
                        c.position = look - side * 40f + Vector3.forward * -150f - rt.up * 15f;
                        c.LookAt(look);
                        break;
                    }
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
