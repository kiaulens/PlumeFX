// PlumeFX - shared core (no KSP dependencies): runs in the game (PlumeFX.dll) and in the Unity preview.
// Units: "local" positions = in the coordinate system of the celestial body (centre = origin), world = Unity world.
// The smoke volumes hang on the celestial body (children of its transform): Unity moves them along (floating origin,
// Krakensbane, rotation of the planet). Old, distant sections are therefore only rarely recomputed (frame rate).
// C# 5 (compiled for KSP with the .NET Framework csc).
//
// Structure of a plume (solid rocket boosters, modelled on the Space Shuttle):
//   nozzle -> near field (narrow, dense, boiling, glowing jet from the nozzle exit; several boosters: one jet each)
//         -> column head (handover, same width and density) -> standing smoke column (large, calm billows)
//            that spreads over many minutes, twists (the wind turns with altitude) and dissolves into shreds.
//   On the ground: ground cloud of large billows - the jet pushes the smoke onto the ground and sideways, it rises at the edge.
// A volume is a set of chains (capsules) and spheres. Whatever overlaps lies in the SAME volume and is computed in one
// pass: at launch the lowest column section also carries the near field, the booster jets and the ground cloud.
// So there are no ordering errors between volumes drawn separately.
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PlumeFX
{
    internal static partial class Cfg
    {
        public static bool enabled = true;
        public static bool debugLog = false;
        public static float densityCutoff = 0.004f;
        public static float maxDistance = 600000f;       // m: volumes farther away are not drawn (the column is visible from orbit)
        public static int steps = 64;
        public static int shadowSteps = 4;
        public static float brightness = 1f;
        public static float columnRadius = 3.0f;
        public static float thickness = 25f;
        public static float boil = 0.35f;
        public static bool shadows = true;
        public static float jetFlow = 25f;             // m/s per m of nozzle diameter: the pattern in the jet streams away from the nozzle
        public static float fire = 3f;                 // glow of the hot exhaust at the nozzle
        public static float glow = 1.0f;               // firelight of the flame on the smoke right around it
        public static float flicker = 0.4f;            // the firelight and the flame flicker with the boiling exhaust (0 = steady)
        public static float crevice = 0.3f;            // crevices between the small lumps darker (cauliflower; 0 = flat)
        public static float flameLength = 7f;          // x nozzle diameter (sea level, full thrust)
        public static float flameBoost = 14f;          // extra flame length on the ground (x nozzle diameter), decreases with altitude
        public static float fireBoost = 1.4f;          // extra brightness of the fire jet on the ground (decreases with altitude)
        public static float jetDensity = 1f;           // density of the smoke right behind the nozzle
        public static bool splitJets = true;           // several boosters with spacing: a jet of its own per booster
        public static bool groundCloud = true;         // ground cloud at launch (in the same volume as the column foot)
        public static float groundSize = 1f;           // size of the ground cloud
        public static float groundRange = 12f;         // reach of the jet to the ground (x nozzle diameter, +25 m)
        public static float groundDrift = 0.7f;        // ground cloud and column foot drift with the surface wind (1 = fully)
        public static float columnFoot = 0.5f;         // column foot after liftoff: radius x size of the ground cloud (0 = off)
        public static float columnCloudStyle = 1f;     // column in the style of the ground cloud (large connected billows; 0 = finer, more ragged billows)
        public static float windDrift = 0.3f;          // how strongly the smoke drifts with the wind (1 = fully)
        public static float windShear = 1f;            // the wind turns and grows with altitude: the trail twists over time
        public static float columnSpacing = 2.0f;
        public static float trailLife = 1500f;         // s: the smoke trail stays at most this long (shorter low down), dissolves slowly
        public static int maxVolumes = 0;              // 0 = unlimited
        public static int updateBudget = 40;           // old, distant sections: this many are recomputed per frame
        public static bool useDepth = true;
        public static float resolution = 0.5f;          // the smoke is computed at this fraction of the screen resolution (per axis) and upsampled by depth
        public static bool temporal = true;             // fewer samples per frame, averaged over the frames (reprojected history)
        public static int quality = 3;                  // 1 potato .. 3 default (the values here) .. 4 NASA (see Quality)
        public static float srbStrength = 1f, keroloxStrength = 0f, methaloxStrength = 0f, hydrogenStrength = 0f;
        public static float windSpeed = 3f, windMin = 0.2f, windMax = 1.4f;

        public static void Log(string s) { if (debugLog) Debug.Log("[PlumeFX] " + s); }    // diagnostics: only with debugLog
        public static void Info(string s) { Debug.Log("[PlumeFX] " + s); }                   // a few lines always (start, errors)
    }

    // Quality levels (the game's settings menu / PluginData/PlumeFX.cfg): 1 lightest .. 4 finest. Level 3 uses the
    // values of Settings.cfg as they are; the others scale them. The renderer reads the effective values from here.
    internal static class Quality
    {
        public const int Min = 1, Max = 4, Default = 3;
        public static float resolution = 0.5f, temporalScale = 1f, cellScale = 1f, jetCellScale = 1f;
        public static float heavyStep = 1f, maxSteps = 320f, tStop = 0.02f;   // the march (_PFXQuality): bound the longest rays
        public static int steps = 64, shadowSteps = 4, updateBudget = 40;
        public static bool shadows = true;

        // what each level costs at most (fps, %), measured in KSP at 2560x1440 (RTX 5090, Learstar A1: liftoff, climb, wide view
        // against the same flight without PlumeFX): 1: 4.2-4.6 %, 2: 6.0-6.5 %, 3: 8.1-9.0 %, 4: 10.2-13.8 %
        static readonly int[] cost = { 0, 5, 7, 10, 15 };
        public static int CostPercent(int q) { return cost[Mathf.Clamp(q, Min, Max)]; }

        public static void Apply()
        {
            int q = Mathf.Clamp(Cfg.quality, Min, Max);
            float res = Cfg.resolution, stepK = 1f, cellK = 1f, jetK = 1f, budK = 1f, tK = 1f, hK = 1f, maxIt = 320f, ts = 0.02f;
            int sh = Cfg.shadowSteps;
            bool shad = Cfg.shadows;
            switch (q)
            {
                case 1:   // potato: a third of the resolution, coarse grids, fewer samples, no smoke shadow on the ground
                    res = Cfg.resolution * 0.66f; stepK = 0.6f; tK = 1.4f; cellK = 0.3f; jetK = 0.45f; budK = 0.5f; sh = Mathf.Max(1, sh - 2); shad = false;
                    hK = 2f; maxIt = 96f; ts = 0.06f;
                    break;
                case 2:   // frugal: a third of the resolution, smaller grids, a little fewer samples
                    res = Cfg.resolution * 0.66f; stepK = 0.75f; tK = 1.25f; cellK = 0.5f; jetK = 0.7f; budK = 0.6f; sh = Mathf.Max(2, sh - 1);
                    hK = 1.7f; maxIt = 120f; ts = 0.05f;
                    break;
                case 4:   // NASA: full resolution, finer grids, more samples
                    res = Cfg.resolution * 2f; stepK = 1.25f; tK = 0.85f; cellK = 1.6f; jetK = 1.4f; budK = 1.5f; sh = sh + 2;
                    break;
            }
            resolution = Mathf.Clamp(res, 0.2f, 1f);
            steps = Mathf.Max(16, Mathf.RoundToInt(Cfg.steps * stepK));
            shadowSteps = Mathf.Clamp(sh, 1, 8);
            temporalScale = tK; cellScale = cellK; jetCellScale = jetK;
            heavyStep = hK; maxSteps = maxIt; tStop = ts;
            Shader.SetGlobalVector("_PFXQuality", new Vector4(heavyStep, maxSteps, tStop, 0f));
            updateBudget = Mathf.Max(4, Mathf.RoundToInt(Cfg.updateBudget * budK));
            shadows = shad;
        }
    }

    internal class SmokeType
    {
        public string name;
        public Color color;
        public float opacity;     // opacity (extinction)
        public float life;        // s
        public float size;        // radius factor
        public float growth;      // r = r0 * (1 + growth * sqrt(age))
        public float ground;      // ground cloud factor
        public float columnMaxH;  // m above ground (<0 = unlimited)
        public float rise;        // m/s^2
        public float strength;

        public static SmokeType SRB, Kerolox, Methalox, Hydrogen;

        public static void Init()
        {
            SRB = new SmokeType { name = "Solid", color = new Color(0.99f, 0.96f, 0.91f), opacity = 1.0f, life = Cfg.trailLife, size = 1.3f, growth = 0.8f, ground = 2.2f, columnMaxH = -1f, rise = 0.5f, strength = Cfg.srbStrength };
            Kerolox = new SmokeType { name = "Kerolox", color = new Color(0.84f, 0.83f, 0.82f), opacity = 0.35f, life = Cfg.trailLife * 0.3f, size = 0.9f, growth = 0.55f, ground = 1.0f, columnMaxH = -1f, rise = 0.4f, strength = Cfg.keroloxStrength };
            Methalox = new SmokeType { name = "Methalox", color = new Color(0.92f, 0.92f, 0.92f), opacity = 0.2f, life = Cfg.trailLife * 0.2f, size = 0.8f, growth = 0.55f, ground = 0.8f, columnMaxH = -1f, rise = 0.4f, strength = Cfg.methaloxStrength };
            Hydrogen = new SmokeType { name = "Hydrogen", color = new Color(1f, 1f, 1f), opacity = 0.25f, life = Cfg.trailLife * 0.1f, size = 1.0f, growth = 0.5f, ground = 1.0f, columnMaxH = 150f, rise = 0.8f, strength = Cfg.hydrogenStrength };
        }
    }

    internal class Pt
    {
        public Vector3 pos;      // local
        public Vector3 vel;
        public float r0, age, life, dens0, squash, rise, drag, rMin;
        public float rVar = 1f;       // random size, grows in only with age (no jump at the column head)
        public float gMul = 1f;       // growth: smoke born on the ground barely swells (the rocket stays visible)
        public float gNear, gMul0, sq0;   // born on the ground (0..1) with start values: swells once the rocket is high enough
        public float wide = 1f, wideT = 1f, rFootT;   // column foot: width (factor), target and target radius (m) - fills the middle after liftoff
        public float foot;                // 0..1: how much the point belongs to the column foot (1 at the bottom, 0 from ~2.5 cloud sizes up)
        public float ramp = 0.6f;     // s in which the puff swells from small to its size
        public float rStart = 0.55f;  // start size (fraction of r0)
        public float fadeIn = 0.05f;  // s fade-in
        public float lumpW = 1f;      // billows (cauliflower): 1 = full, small = smooth shape (jet right at the nozzle)
        public float jetW;            // share of the fine jet pattern streaming away from the nozzle
        public Vector3 updPos;        // position, radius, density and blends at the last rebuild of its volume (how fast old
        public float updRad = -1f;    // smoke changes)
        public float updDens, updYw, updEb, updLw;

        public Pt Clone()
        {
            return new Pt { pos = pos, vel = vel, r0 = r0, age = age, life = life, dens0 = dens0, squash = squash, rise = rise, drag = drag, rMin = rMin, rVar = rVar, gMul = gMul, gNear = gNear, gMul0 = gMul0, sq0 = sq0, wide = wide, wideT = wideT, rFootT = rFootT, foot = foot, ramp = ramp, fadeIn = fadeIn, rStart = rStart, lumpW = lumpW, jetW = jetW };
        }
    }

    internal struct Flame { public Vector3 a, b; public float r, bright; }   // fire jet: nozzle exit -> tip (local)

    // Ground cloud: smoke parcels (spheres) in the same volume as the column foot. They shoot out with the jet (from the
    // trench exits or from the impact point), brake, swell, rise and merge at the head - the cloud grows
    // by new parts, not by scaling up.
    internal class Lobe
    {
        public Vector3 pos, vel;          // local
        public Vector3 origin;            // emission point (trench exit or impact): the parcels fan out from there
        public float r, dens, squash, age;
        public float v0;                  // initial momentum: once the parcel has lost enough of it, it rolls up (the head towers up)
        public float roll;                // 0 = flat, fast layer .. 1 = rolled up (billow, tower further out)
        public float capF = 1f, sqF = 1f, growF = 1f;   // random per parcel: final size, tower shape, growth
        public int stream, seq;           // stream (0..MaxExits-1 = trench exit, MaxExits+ = direction from the impact) and order within it
        public Lobe into;                 // merges into this parcel
        public float prot;                // while merging: how far it still sticks out of the target (m; < 0 = inside)
        public float linkW;               // drawn link (bridge) to the next parcel of its stream: strength, fades out
        public Lobe linkTo;
        public bool linkedFrom;           // a bridge of the stream ends at this parcel (drawing)
        public bool dead;
        // terrain: the parcel lies on the visible ground (pad, terrain), not in the flame shaft under the pad
        public bool gInit;
        public Vector3 gQ;                // where the ground was last probed
        public float gD, gH;
        // still in the fast stream (drawn as a chain: one connected jet instead of separate spheres)
        public bool Streaming { get { return into == null && !dead && age < 2.5f && vel.sqrMagnitude > 15f * 15f; } }
    }

    internal class GroundCloud
    {
        public Vector3 centerL, upL, e1L, e2L, hitNowL;
        public float age, M, R, Rmax, feedS, rJet, tLeave, life, densBase, gNoz;
        public const int MaxExits = 4;                             // flame trenches per pad (KSC: none, three or two by level)
        public int nExit;                                          // flame trenches: exits in use (0 = none found)
        public Vector3[] exitL = new Vector3[MaxExits], exitDir = new Vector3[MaxExits];
        public float exitDist;
        public float[] emitAcc = new float[MaxExits + 1];          // per trench exit, the last one for the radial parcels
        public int seqNext, radialK;
        public float radialPhase = UnityEngine.Random.value * 6.2832f;
        public bool feeding, dead;
        public float rW, noiseS;          // typical parcel size (r^3-weighted: the big billows) and the matching noise
        public float rRefSm, extH, extV;  // smoothed for drawing: light sampling length, horizontal/vertical extent
        public float clearC;              // 0..1: clear zone around the rocket (the jet blows the smoke aside while it is low)
        // random per launch (not exaggerated): reach, height of the towers, width of the fan; per trench side the strength
        public float reachF = 1f, heightF = 1f, widthF = 1f;
        public float[] exitF = new float[] { 1f, 1f, 1f, 1f };    // per trench side: amount and momentum (one side dominates)
        public float[] sideH = new float[] { 1f, 1f, 1f, 1f };    // per trench side: height of the towers
        public bool anyYoung;                             // young parcels present (shader: fine knobs)
        public Vector3 noiseK;
        public List<Lobe> lobes = new List<Lobe>();
        public int stPile, stRed, stRefused, stDropped, stDied;   // statistics (preview log): merges begun, refused, not drawn, removed
    }

    internal class Volume
    {
        public const int MAXP = 128;      // points per volume (shader arrays, bit masks with 128 bits)
        public const int MAXF = 8;        // flames per volume
        public const int COLMAX = 12;     // split columns into short sections: tight boxes -> finer steps
        public const int MERGEMAX = 16;   // old, thinned-out sections may become this long when merged
        public int id;
        public List<Pt> pts = new List<Pt>();   // chain of the smoke column (with its own near field: its points)
        public bool open = true;
        public bool dead;
        public SmokeType type;
        public float growth;
        public GameObject go;
        public MeshRenderer mr;           // only for the shadow (ShadowCaster pass); the smoke itself is drawn by the command buffer
        public Material mat;              // own material: the element arrays and light of this volume
        public bool visible;              // drawn this frame
        public bool heavy;                // has the exact jet at the nozzle or flames: also pass 2 (the heavy rays)
        public float sortD;
        public Vector4 rect;              // on the screen this frame (uv from the bottom left)
        public RenderTexture gA, gB, gL;  // voxel grids (renderer v2): coarse density, noise shares, light
        public RenderTexture gC;          // coarse occupancy (blocks of 8x8x8 cells) for jumping over empty air
        public int nx, ny, nz;            // cells of the grids (used by the last bake)
        public int ax, ay, az;            // cells allocated: at least the used ones (room to grow - a growing section reallocated
                                          // its grids every frame, ~0.3 ms; or a larger grid from the pool)
        public int hx, hy, hz;            // a new head section: allocate at least what the last one grew to
        public RenderTexture gJA, gJB;    // jet grid: the narrow jet at the nozzle finely, in a box along the jet axis (A, B)
        public int jx, jy, jz;
        public Vector3 noiseSeed;
        public float noiseScale;          // fixed from the first draw (old smoke: grows with the spreading)
        public Vector3 noiseK, noiseKY;   // offset in noise space (moving the reference point without a jump)
        public Vector3 anchorL;           // reference point of the noise (drifts with the wind)
        public bool anchored;
        public bool jet;                  // own near field while no column carries it (thin air, vacuum)
        public Plume owner;
        public bool fadeStart, fadeEnd;   // overlap with the previous/next section
        public Volume prevSec, nextSec;   // neighbouring sections of the column (old sections are merged)
        public GroundCloud cloud;         // ground cloud (only in the lowest column section)
        // set every frame by the emitter (local)
        public bool host;                 // draws the near field: virtual points, booster jets, flames
        public List<Flame> flames = new List<Flame>();
        public Vector3 jetOriginL;
        public Vector3 fineA, fineB;
        public float fineR, fineStep;     // region with fine steps (narrow jet)
        // update (distant, old sections rarely)
        public int lastUpd = int.MinValue / 2;
        public float accUT, accDt;        // time accumulated since the last simulation
        public Vector3 boxC, boxS;        // local
        public Vector3 drawC;             // centre as drawn this frame (boxC carried on with driftV)
        public float radiusMax;
        public bool drawable, nearCam;
        public float camDist = 1e9f;
        public float newestAge;
        // how fast an old section changes (rebuilt when that shows on the screen, not every n frames)
        public Vector3 updC;              // box centre, radius and noise scale at the last rebuild
        public float updR, updNS;
        public float moveRate = 1e9f;     // m per game second the billows moved and grew between the last two rebuilds
        public float lookRate = 1e9f;     // and the change of their density and blends per game second
        public Vector3 driftV;            // mean velocity of its billows at the last rebuild: drawn moving on until the next one
        public float sinceUT, sinceDt;    // game and real time since the last rebuild
        public float bakeDist;            // camera distance the grids were baked for
        public Transform parentT;         // the transform the box hangs on (the body; the draw computes its matrices from it)
        public bool mrOn;                 // shadow renderer enabled (set only when it changes)
    }

    internal class Plume
    {
        public Volume column, jet, groundVol;
        public bool touched;
        public PlumeInput lastIn;         // the last input: held through short gaps in the emission
        public Transform lastBt;
        public float lastEmitT;           // real time of the last emission
        public double lastGameT;          // game time of the last emission
        public double lastVelUT;          // game time of the last speed sample
        public int idleFrames;            // frames without emission so far
        public List<Vector3> lastNozL = new List<Vector3>(), lastTrenchL = new List<Vector3>();   // the last input, body-local
        public Vector3 lastEmitInL, lastDirInL;
        public int holdN, holdMax;        // gaps held since the last log line, longest
        public float holdLogT = -100f;
        public string dbg = "";
        // near field as virtual points at the head of the open column: from the head to the nozzle (local)
        public bool jetActive;
        public List<Pt> vPts = new List<Pt>();
        public int nVirt;
        public bool virtCut;              // one shared jet: the chain ends flat at the nozzle
        // several boosters with spacing: one chain per nozzle (end, middle, near nozzle, nozzle), in the same volume as the column
        public bool split;
        public List<Pt> jetPts = new List<Pt>();
        public int nJets;
        public List<Flame> flames = new List<Flame>();
        public Vector3 emitL, dirL, fineA, fineB;
        public float fineR, fineStep;
        // shared by all sections of the plume: noise pattern and density reference
        public bool noiseInit;
        public float noiseScale, extRef, jetScale, flameScaleR, flameScaleA;
        public float flick = 1f;          // flicker of flame and firelight this frame
        public Vector3 noiseSeed, anchorL;
        public Vector3 jetPhase, flamePhase;   // flow in noise space (wrapping, no loss of precision)
        public float flowSpeed, flameSpeed;
        public float fireFog;             // self-glow of the hot smoke at the nozzle
        public float flameI;              // 0..1: long, wide, blazing fire jet (on the ground)
        public float flameX;              // expansion of the exhaust in thin air (0 on the ground, up to 3): the flame cone opens
        public Vector3 vRocketL;          // velocity of the nozzle (local, smoothed)
        public float jetH;                // jet length (handover to the column)
        public float vRocket;             // speed of the nozzle (smoothed): slow = much smoke per metre, thick column
        public Vector3 lastEmitL;
        public bool hasLast, vValid;
    }

    internal struct Glow { public Vector3 pos, posB; public float strength; public float radius; }   // line source (local)

    // input per plume and frame (computed by the game or the preview)
    internal class PlumeInput
    {
        public SmokeType type;
        public Vector3 emitW;        // centroid of the nozzle exits (world)
        public Vector3 dir;          // exhaust direction (world)
        public float thr;            // throttle 0..1
        public float dEff;           // effective nozzle diameter (square root of the sum of d^2)
        public float dMax;
        public float spread;         // bundle width (max. distance of a nozzle from the axis)
        public float tTot;           // sum of maximum thrust (kN)
        public float rho;            // air density kg/m^3
        public float hGround;        // height above ground (m)
        public List<Vector3> nozW = new List<Vector3>();   // nozzle exits (world)
        public List<float> nozD = new List<float>();       // exit diameter per nozzle (m)
        public List<Vector3> trenchW = new List<Vector3>(); // exits of the launch pad's flame trenches (world), if any
    }

    internal delegate bool GroundHitFn(Vector3 from, Vector3 dir, float range, out Vector3 hit, out float dist);
    internal delegate float SurfaceRadiusFn(Vector3 local);

    // shader property ids (setting uniforms by name hashes the string every time)
    internal static class Pid
    {
        public static readonly int _AmbientColor = Shader.PropertyToID("_AmbientColor");
        public static readonly int _BlockSize = Shader.PropertyToID("_BlockSize");
        public static readonly int _Boil = Shader.PropertyToID("_Boil");
        public static readonly int _BounceColor = Shader.PropertyToID("_BounceColor");
        public static readonly int _BoxInv = Shader.PropertyToID("_BoxInv");
        public static readonly int _GridMaxUV = Shader.PropertyToID("_GridMaxUV");
        public static readonly int _BoxMax = Shader.PropertyToID("_BoxMax");
        public static readonly int _BoxMin = Shader.PropertyToID("_BoxMin");
        public static readonly int _BoxSize = Shader.PropertyToID("_BoxSize");
        public static readonly int _CloudC = Shader.PropertyToID("_CloudC");
        public static readonly int _CloudK = Shader.PropertyToID("_CloudK");
        public static readonly int _CloudP = Shader.PropertyToID("_CloudP");
        public static readonly int _CloudRW = Shader.PropertyToID("_CloudRW");
        public static readonly int _CloudYoung = Shader.PropertyToID("_CloudYoung");
        public static readonly int _CoarseN = Shader.PropertyToID("_CoarseN");
        public static readonly int _ColStyle = Shader.PropertyToID("_ColStyle");
        public static readonly int _ColWarp = Shader.PropertyToID("_ColWarp");
        public static readonly int _Count = Shader.PropertyToID("_Count");
        public static readonly int _Erosion = Shader.PropertyToID("_Erosion");
        public static readonly int _Extinction = Shader.PropertyToID("_Extinction");
        public static readonly int _FadeInSeg = Shader.PropertyToID("_FadeInSeg");
        public static readonly int _FadeOutSeg = Shader.PropertyToID("_FadeOutSeg");
        public static readonly int _SecFadeInA = Shader.PropertyToID("_SecFadeInA");
        public static readonly int _SecFadeInB = Shader.PropertyToID("_SecFadeInB");
        public static readonly int _SecFadeOutA = Shader.PropertyToID("_SecFadeOutA");
        public static readonly int _SecFadeOutB = Shader.PropertyToID("_SecFadeOutB");
        public static readonly int _FineA = Shader.PropertyToID("_FineA");
        public static readonly int _FineB = Shader.PropertyToID("_FineB");
        public static readonly int _FineR = Shader.PropertyToID("_FineR");
        public static readonly int _FineStep = Shader.PropertyToID("_FineStep");
        public static readonly int _FireFog = Shader.PropertyToID("_FireFog");
        public static readonly int _FlA = Shader.PropertyToID("_FlA");
        public static readonly int _FlB = Shader.PropertyToID("_FlB");
        public static readonly int _FlPhase = Shader.PropertyToID("_FlPhase");
        public static readonly int _FlScale = Shader.PropertyToID("_FlScale");
        public static readonly int _FlOpacity = Shader.PropertyToID("_FlOpacity");
        public static readonly int _FlameN = Shader.PropertyToID("_FlameN");
        public static readonly int _Glow = Shader.PropertyToID("_Glow");
        public static readonly int _GlowB = Shader.PropertyToID("_GlowB");
        public static readonly int _GridA = Shader.PropertyToID("_GridA");
        public static readonly int _GridB = Shader.PropertyToID("_GridB");
        public static readonly int _GridC = Shader.PropertyToID("_GridC");
        public static readonly int _GridCell = Shader.PropertyToID("_GridCell");
        public static readonly int _GridL = Shader.PropertyToID("_GridL");
        public static readonly int _GridN = Shader.PropertyToID("_GridN");
        public static readonly int _JetA = Shader.PropertyToID("_JetA");
        public static readonly int _JetB = Shader.PropertyToID("_JetB");
        public static readonly int _JetN = Shader.PropertyToID("_JetN");
        public static readonly int _JetO = Shader.PropertyToID("_JetO");
        public static readonly int _JetOrigin = Shader.PropertyToID("_JetOrigin");
        public static readonly int _JetPhase = Shader.PropertyToID("_JetPhase");
        public static readonly int _JetScale = Shader.PropertyToID("_JetScale");
        public static readonly int _JetU = Shader.PropertyToID("_JetU");
        public static readonly int _JetUi = Shader.PropertyToID("_JetUi");
        public static readonly int _JetV = Shader.PropertyToID("_JetV");
        public static readonly int _JetVi = Shader.PropertyToID("_JetVi");
        public static readonly int _JetW = Shader.PropertyToID("_JetW");
        public static readonly int _JetWi = Shader.PropertyToID("_JetWi");
        public static readonly int _LightCount = Shader.PropertyToID("_LightCount");
        public static readonly int _LightN = Shader.PropertyToID("_LightN");
        public static readonly int _Lumpy = Shader.PropertyToID("_Lumpy");
        public static readonly int _NoiseK = Shader.PropertyToID("_NoiseK");
        public static readonly int _NoiseKY = Shader.PropertyToID("_NoiseKY");
        public static readonly int _NoiseMean = Shader.PropertyToID("_NoiseMean");
        public static readonly int _NoiseOffset = Shader.PropertyToID("_NoiseOffset");
        public static readonly int _NoiseOrigin = Shader.PropertyToID("_NoiseOrigin");
        public static readonly int _NoiseScale = Shader.PropertyToID("_NoiseScale");
        public static readonly int _NoiseTex = Shader.PropertyToID("_NoiseTex");
        public static readonly int _OutA = Shader.PropertyToID("_OutA");
        public static readonly int _OutB = Shader.PropertyToID("_OutB");
        public static readonly int _OutC = Shader.PropertyToID("_OutC");
        public static readonly int _OutL = Shader.PropertyToID("_OutL");
        public static readonly int _PFXTime = Shader.PropertyToID("_PFXTime");
        public static readonly int _Pts = Shader.PropertyToID("_Pts");
        public static readonly int _PtsB = Shader.PropertyToID("_PtsB");
        public static readonly int _PtsC = Shader.PropertyToID("_PtsC");
        public static readonly int _PtsD = Shader.PropertyToID("_PtsD");
        public static readonly int _PtsE = Shader.PropertyToID("_PtsE");
        public static readonly int _ShadowLen = Shader.PropertyToID("_ShadowLen");
        public static readonly int _ShadowSteps = Shader.PropertyToID("_ShadowSteps");
        public static readonly int _SmokeColor = Shader.PropertyToID("_SmokeColor");
        public static readonly int _SmoothK = Shader.PropertyToID("_SmoothK");
        public static readonly int _SunColor = Shader.PropertyToID("_SunColor");
        public static readonly int _SunDir = Shader.PropertyToID("_SunDir");
        public static readonly int _Up = Shader.PropertyToID("_Up");
        public static readonly int _YoungScale = Shader.PropertyToID("_YoungScale");
    }

    internal class PlumeSystem
    {
        public Material mat;
        public Mesh cube;
        public List<Volume> volumes = new List<Volume>();
        public Dictionary<string, Plume> plumes = new Dictionary<string, Plume>();
        public List<Glow> glows = new List<Glow>();
        public GroundHitFn groundHit;
        public SurfaceRadiusFn surfaceRadius;
        public float bodyRadius = 600000f;
        // game clock (KSP: universal time, it advances with the physics steps; the preview: its simulation time). Unset: Time.time
        public double ut = double.NaN;
        double NowUT() { return double.IsNaN(ut) ? Time.time : ut; }
        // debugging (preview): where the plume's near field is anchored now (local), its measured speed
        public bool PlumeState(string key, out Vector3 emitL, out float vRocket)
        {
            Plume pl; emitL = Vector3.zero; vRocket = 0f;
            if (!plumes.TryGetValue(key, out pl)) return false;
            emitL = pl.emitL; vRocket = pl.vRocket;
            return true;
        }
        Transform bodyT;
        Vector4[] bufP = new Vector4[Volume.MAXP], bufB = new Vector4[Volume.MAXP], bufC = new Vector4[Volume.MAXP], bufD = new Vector4[Volume.MAXP], bufE = new Vector4[Volume.MAXP];
        Vector4[] bufG = new Vector4[MaxGlows], bufG2 = new Vector4[MaxGlows], bufFA = new Vector4[Volume.MAXF], bufFB = new Vector4[Volume.MAXF];
        // points of a volume while assembling (local)
        int eN;
        Vector3[] eP = new Vector3[Volume.MAXP];
        float[] eR = new float[Volume.MAXP], eD = new float[Volume.MAXP], eSq = new float[Volume.MAXP], eLw = new float[Volume.MAXP], eJw = new float[Volume.MAXP], eYw = new float[Volume.MAXP], eEb = new float[Volume.MAXP], eCs = new float[Volume.MAXP];
        bool[] eLink = new bool[Volume.MAXP];
        float[] eLinkW = new float[Volume.MAXP];   // strength of the link (ground cloud streams: it fades before it is dropped)
        int[] eCut = new int[Volume.MAXP];
        float lastRenderTime = -1f;
        Vector3 lastWind;
        List<Lobe> lobeSel = new List<Lobe>();
        float renderDt;                   // time since the last frame (render time)
        Vector3 camNowL;                  // camera of this frame (local)
        int[] stCnt = new int[GroundCloud.MaxExits + 8], stMin = new int[GroundCloud.MaxExits + 8], stMax = new int[GroundCloud.MaxExits + 8];
        // which parcels to draw first when the elements run short: the streams, then the calm ones by size; merging ones last,
        // those deepest inside their target first to go
        static float LobePrio(Lobe L) { return (L.Streaming ? 1000f : 0f) + L.r - (L.into != null ? 500f - 100f * Mathf.Clamp(L.prot / Mathf.Max(L.r, 0.1f), -1f, 1f) : 0f); }
        const float SMOOTHK = 0.4f;       // soft union of the billows (fraction of the radius)
        const float WARP = 0.5f;         // displacement of space in the ground cloud (x billow radius): billow shapes without detached pieces
        const float COLWARP = 0.45f;     // the same for the column (x radius of the chain at that point): like the ground cloud, without shreds
        float cRh, cHc;                   // extent of the ground cloud in the volume being built (horizontal, height)
        int frame, rrStart, nextId;
        public int statUpdated;
        public bool forceAll;             // preview: recompute all volumes in this frame
        float lifeSeed = UnityEngine.Random.value * 100f;

        // near field: nodes from the column head to the nozzle (fraction of the jet length), density, billows, jet pattern
        static readonly float[] NX = { 0.6f, 0.25f, 0f };
        static readonly float[] ND = { 1.35f, 1.45f, 1.5f };
        static readonly float[] NL = { 0.95f, 0.9f, 0.8f };   // lumpy right from the nozzle (the exhaust in the photos boils from the exit plane on)
        static readonly float[] NJ = { 0.75f, 1f, 1f };

        public PlumeSystem(Shader shader, Shader composite, ComputeShader voxel, Texture3D noise, Mesh cubeMesh)
        {
            mat = new Material(shader);
            mat.SetTexture("_NoiseTex", noise);
            noiseTex = noise;
            cube = cubeMesh;
            if (composite != null) compMat = new Material(composite);
            voxelCS = voxel;
            if (voxelCS != null) { kBake = voxelCS.FindKernel("Bake"); kLight = voxelCS.FindKernel("Light"); kCoarse = voxelCS.FindKernel("Coarse"); kBakeJet = voxelCS.FindKernel("BakeJet"); }
            props.cs = voxelCS;
            Camera.onPreCull += OnPreCull;
        }

        // ---------- voxel grids (renderer v2) ----------
        // Whenever a volume is rebuilt, the compute shader bakes its coarse smoke (grids A, B) and its light (grid L) over
        // the box; the ray march samples them. Cells of about a quarter of the typical billow radius, at most MaxCells
        // (coarser for far volumes), quantised to multiples of 8 so that a growing box does not reallocate every frame.
        public ComputeShader voxelCS;
        Texture3D noiseTex;
        int kBake = -1, kLight = -1, kCoarse = -1, kBakeJet = -1;
        const float MaxCellsHost = 3500000f, MaxCellsOther = 300000f;
        const float MaxCellsJet = 300000f;
        const int MaxGlows = 8;                   // firelight sources per volume (shader MAXGLOW)        // jet grid (rebuilt with the volume, i.e. every frame while the engines burn)
        const long BakeCellsPerFrame = 2000000;   // optional rebuilds (old sections) per frame
        public static float RebuildPix = 0.35f;    // old sections are rebuilt when they changed by this many screen pixels (past the
                                                   // drift they are drawn moving on with) ...
        public static float RebuildLook = 0.03f;   // ... or their density changed by this share (blends: by this much) ...
        public static float RebuildLookNear = 0.01f;   // (near the camera)
        float lookChange;                          // BuildVolume: largest change of a billow's density and blends since the last rebuild
        public static float RebuildMaxAge = 1f;    // ... or after this many seconds (sun, fading)
        public static float RebuildMaxAgeNear = 0.5f;
        const float NearDist = 1500f;              // m: near the camera (rebuilt when due whatever the budget)
        float pixK = 0.001f;                       // size of a screen pixel per metre of distance (last camera drawn)

        // the uniforms of a volume go to its material (ray march, shadow) and/or, for baking, to the compute shader - each
        // only where it is read (the element arrays only to the bake: the march reads the grids)
        sealed class Props
        {
            public Material m;
            public ComputeShader cs;
            public void SetVector(int n, Vector4 v) { m.SetVector(n, v); if (cs != null) cs.SetVector(n, v); }
            public void SetFloat(int n, float f) { m.SetFloat(n, f); if (cs != null) cs.SetFloat(n, f); }
            public void BakeArray(int n, Vector4[] a) { if (cs != null) cs.SetVectorArray(n, a); }
            public void BakeVector(int n, Vector4 v) { if (cs != null) cs.SetVector(n, v); }
            public void BakeFloat(int n, float f) { if (cs != null) cs.SetFloat(n, f); }
            public void MarchArray(int n, Vector4[] a) { m.SetVectorArray(n, a); }
            public void MarchVector(int n, Vector4 v) { m.SetVector(n, v); }
            public void MarchFloat(int n, float f) { m.SetFloat(n, f); }
        }

        // uniforms that are the same for every volume: once per frame (globally for the materials)
        void SetFrameConstants()
        {
            Shader.SetGlobalFloat("_Steps", Quality.steps);
            Shader.SetGlobalVector("_PFXQuality", new Vector4(Quality.heavyStep, Quality.maxSteps, Quality.tStop, 0f));
            Shader.SetGlobalFloat("_UseDepth", Cfg.useDepth ? 1f : 0f);
            Shader.SetGlobalFloat("_ShadowThreshold", 0.45f);
            Shader.SetGlobalVector("_GlowColor", new Color(1f, 0.52f, 0.2f));   // warm, orange-red further away
            Shader.SetGlobalFloat("_Boil", Cfg.boil);
            Shader.SetGlobalFloat("_Erosion", 0.48f);
            Shader.SetGlobalFloat("_NoiseMean", NoiseMean);
            Shader.SetGlobalFloat("_Crevice", Mathf.Clamp01(Cfg.crevice));
            if (voxelCS == null) return;
            voxelCS.SetFloat(Pid._Boil, Cfg.boil);
            voxelCS.SetFloat(Pid._Erosion, 0.48f);
            voxelCS.SetFloat(Pid._NoiseMean, NoiseMean);
            voxelCS.SetFloat(Pid._Lumpy, 0.85f);
            voxelCS.SetFloat(Pid._SmoothK, SMOOTHK);
            voxelCS.SetFloat(Pid._ColWarp, COLWARP);
        }
        readonly Props props = new Props();

        static int Cells(float len, float cell) { return Mathf.Clamp(Mathf.CeilToInt(len / cell / 8f) * 8, 8, 256); }

        static RenderTexture Grid(int x, int y, int z, string name, RenderTextureFormat f)
        {
            RenderTexture rt = new RenderTexture(x, y, 0, f, RenderTextureReadWrite.Linear);
            rt.name = name;
            rt.dimension = TextureDimension.Tex3D;
            rt.volumeDepth = z;
            rt.enableRandomWrite = true;
            rt.useMipMap = false;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.filterMode = FilterMode.Bilinear;
            rt.Create();
            return rt;
        }

        // grid sizes of the live volumes (log, viewer measurement)
        public string GridStats()
        {
            long cells = 0;
            string s = "";
            foreach (Volume v in volumes)
            {
                if (v.dead || v.gA == null) continue;
                cells += (long)v.nx * v.ny * v.nz;
                if (s.Length < 120) s += (s.Length > 0 ? ", " : "") + v.nx + "x" + v.ny + "x" + v.nz + " (" + (v.boxS.x / v.nx).ToString("0.0") + " m)";
                if (v.gJA != null)
                {
                    cells += (long)v.jx * v.jy * v.jz;
                    s += " + jet " + v.jx + "x" + v.jy + "x" + v.jz + " (" + ((v.fineR * 3f + 1f) / v.jx * 100f).ToString("0") + " cm)";
                }
            }
            return "grids " + s + "; " + (cells / 1000) + "k cells, " + (cells * 16 / (1024 * 1024)) + " MB";
        }

        // The grids of dead or reallocated volumes wait in a pool for the next allocation that fits: creating and freeing
        // the 3D textures cost ~0.3 ms of the main thread each time, and at speed a new head section comes every ~0.3 s.
        // The bake fills the part of a grid it uses (and the reads never go further), so a larger one fits as well.
        sealed class GridSet { public RenderTexture a, b, l, c; public int x, y, z; public bool jet; public float t; }
        readonly List<GridSet> gridPool = new List<GridSet>();
        const int PoolMax = 12;          // sets kept at most
        const float PoolLife = 5f;       // s unused, then freed (the memory of a trail that ended)
        int statPoolHit, statPoolNew;

        void KillGrids(Volume v)
        {
            KillMain(v);
            KillJet(v);
        }

        void KillMain(Volume v)
        {
            if (v.gA != null) GiveSet(new GridSet { a = v.gA, b = v.gB, l = v.gL, c = v.gC, x = v.ax, y = v.ay, z = v.az });
            v.gA = v.gB = v.gL = v.gC = null;
        }

        void KillJet(Volume v)
        {
            if (v.gJA != null) GiveSet(new GridSet { a = v.gJA, b = v.gJB, x = v.jx, y = v.jy, z = v.jz, jet = true });
            v.gJA = v.gJB = null;
        }

        void GiveSet(GridSet g)
        {
            g.t = Time.realtimeSinceStartup;
            gridPool.Add(g);
            while (gridPool.Count > PoolMax) { FreeSet(gridPool[0]); gridPool.RemoveAt(0); }
        }

        // the smallest pooled set with at least x0/y0/z0 and at most x1/y1/z1 cells (null: none)
        GridSet TakeSet(bool jet, int x0, int y0, int z0, int x1, int y1, int z1)
        {
            int best = -1;
            long bestV = long.MaxValue;
            for (int i = 0; i < gridPool.Count; i++)
            {
                GridSet g = gridPool[i];
                if (g.jet != jet || g.x < x0 || g.y < y0 || g.z < z0 || g.x > x1 || g.y > y1 || g.z > z1) continue;
                if (Lost(g.a) || Lost(g.b) || (!jet && (Lost(g.l) || Lost(g.c)))) continue;
                long n = (long)g.x * g.y * g.z;
                if (n < bestV) { bestV = n; best = i; }
            }
            if (best < 0) { statPoolNew++; return null; }
            GridSet r = gridPool[best];
            gridPool.RemoveAt(best);
            statPoolHit++;
            return r;
        }

        void ExpirePool()
        {
            float now = Time.realtimeSinceStartup;
            for (int i = gridPool.Count - 1; i >= 0; i--)
                if (now - gridPool[i].t > PoolLife || now < gridPool[i].t) { FreeSet(gridPool[i]); gridPool.RemoveAt(i); }
        }

        static void FreeSet(GridSet g) { Kill(g.a); Kill(g.b); Kill(g.l); Kill(g.c); }

        public bool skipBake;             // viewer measurement: keep the grids of the last bake
        public static int skipKernels;    // viewer measurement: 1 Bake, 2 Light, 4 Coarse, 8 BakeJet are not dispatched
        public static bool DumpHost;      // debugging (preview): log the elements of the next host volume built
        int statRealloc;                  // (log: summed since the last State line) grids allocated (and the time it took);
        long pRealloc;
        readonly int[] statForced = new int[5];   // volumes rebuilt because they must be: open head, jet, near the camera,
                                                  // active ground cloud, young

        void Bake(Volume v, float rRef, float rMin)
        {
            if (voxelCS == null || kBake < 0) return;
            if (skipBake && v.gA != null) return;
            Vector3 S = v.boxS;
            // as fine as the budget allows, but no finer than half the smallest element (the noise adds the fine structure)
            float cell = Mathf.Clamp(rMin * 0.5f, 0.2f, 4f);
            float maxCells = (v.cloud != null || v.host ? MaxCellsHost : MaxCellsOther) * Quality.cellScale;
            // far volumes coarser, but never coarser than ~0.4 of the typical radius and 0.6 of the smallest one (a thin far
            // column, or the narrow column head in thin air, must not vanish between the cells). The distance from the box
            // just set: v.camDist is still the one of the last frame - for a new section measured from the planet's centre,
            // which baked its first frame far too coarsely (one blurred frame at every new section)
            float camDist = Mathf.Max(0f, (v.boxC - camNowL).magnitude - v.radiusMax);
            cell = Mathf.Max(cell, Mathf.Pow(Mathf.Max(S.x * S.y * S.z, 1f) / maxCells, 1f / 3f), Mathf.Min(camDist * 0.0015f, Mathf.Min(rRef * 0.4f, rMin * 0.6f)));
            v.bakeDist = camDist;
            int x = Cells(S.x, cell), y = Cells(S.y, cell), z = Cells(S.z, cell);
            // keep the number of cells while the box changes a little (the cells then stay as fine as they were - the look
            // the smoke was tuned with)
            if (v.gA != null && x <= v.nx && y <= v.ny && z <= v.nz && x >= v.nx * 0.6f && y >= v.ny * 0.6f && z >= v.nz * 0.6f)
            { x = v.nx; y = v.ny; z = v.nz; }
            // The grids are allocated at least as large as used and the bake fills the part it needs (the box maps onto that
            // part). Sections that still grow (the open head, the ground cloud while it is fed) get room to grow and never
            // shrink; a new head section starts as large as the last one grew. The others shrink when they use less than half.
            bool grow = v.open || (v.cloud != null && v.cloud.feeding);
            bool re = v.gA == null || x > v.ax || y > v.ay || z > v.az || (!grow && (2 * x < v.ax || 2 * y < v.ay || 2 * z < v.az));
            if (re)
            {
                long tr0 = Now();
                statRealloc++;
                KillMain(v);
                float room = grow ? 1.25f : 1f;
                int tx = Mathf.CeilToInt(x * room), ty = Mathf.CeilToInt(y * room), tz = Mathf.CeilToInt(z * room);
                if (grow) { tx = Mathf.Max(tx, v.hx); ty = Mathf.Max(ty, v.hy); tz = Mathf.Max(tz, v.hz); }
                // from the pool: at least the cells (a growing one: with its room), at most what would not be shrunk again
                // (a growing one: half more than wanted)
                GridSet g = grow ? TakeSet(false, tx, ty, tz, tx + tx / 2, ty + ty / 2, tz + tz / 2)
                                 : TakeSet(false, x, y, z, 2 * x, 2 * y, 2 * z);
                if (g != null) { v.gA = g.a; v.gB = g.b; v.gL = g.l; v.gC = g.c; v.ax = g.x; v.ay = g.y; v.az = g.z; }
                else
                {
                    v.ax = tx; v.ay = ty; v.az = tz;
                    v.gA = Grid(v.ax, v.ay, v.az, "PlumeFX grid A", RenderTextureFormat.ARGBHalf);
                    v.gB = Grid(v.ax, v.ay, v.az, "PlumeFX grid B", RenderTextureFormat.ARGB32);
                    v.gL = Grid(v.ax, v.ay, v.az, "PlumeFX grid L", RenderTextureFormat.ARGB32);
                    v.gC = Grid((v.ax + 7) / 8, (v.ay + 7) / 8, (v.az + 7) / 8, "PlumeFX grid C", RenderTextureFormat.RHalf);
                    v.gC.filterMode = FilterMode.Point;
                }
                v.mat.SetTexture(Pid._GridA, v.gA);
                v.mat.SetTexture(Pid._GridB, v.gB);
                v.mat.SetTexture(Pid._GridL, v.gL);
                v.mat.SetTexture(Pid._GridC, v.gC);
                pRealloc += Now() - tr0;
            }
            v.nx = x; v.ny = y; v.nz = z;
            int lx = v.nx, ly = v.ny, lz = v.nz;
            // box -> grid coordinates: the used part of the allocation (the bake, the light kernel and the ray march read it)
            Vector4 boxInv = new Vector4((float)x / v.ax / Mathf.Max(S.x, 1e-3f), (float)y / v.ay / Mathf.Max(S.y, 1e-3f), (float)z / v.az / Mathf.Max(S.z, 1e-3f), 0f);
            voxelCS.SetVector(Pid._BoxInv, boxInv);
            v.mat.SetVector(Pid._BoxInv, boxInv);
            // reads stop at the centre of the last used cell: exactly what the clamp at the edge of a grid of the used size gave
            // (beyond the box the edge value continues - the shadow rays of the sections were tuned with that)
            Vector4 maxUV = new Vector4((x - 0.5f) / v.ax, (y - 0.5f) / v.ay, (z - 0.5f) / v.az, 0f);
            voxelCS.SetVector(Pid._GridMaxUV, maxUV);
            v.mat.SetVector(Pid._GridMaxUV, maxUV);
            v.mat.SetFloat(Pid._GridCell, Mathf.Min(S.x / v.nx, Mathf.Min(S.y / v.ny, S.z / v.nz)));
            voxelCS.SetFloat(Pid._PFXTime, lastRenderTime > 0f ? lastRenderTime : 0f);
            voxelCS.SetVector(Pid._GridN, new Vector4(v.nx, v.ny, v.nz, 0f));
            voxelCS.SetVector(Pid._LightN, new Vector4(lx, ly, lz, 0f));
            voxelCS.SetTexture(kBake, Pid._NoiseTex, noiseTex);
            voxelCS.SetTexture(kBake, Pid._OutA, v.gA);
            voxelCS.SetTexture(kBake, Pid._OutB, v.gB);
            if ((skipKernels & 1) == 0) voxelCS.Dispatch(kBake, (v.nx + 7) / 8, (v.ny + 7) / 8, (v.nz + 3) / 4);
            voxelCS.SetTexture(kLight, Pid._GridA, v.gA);
            voxelCS.SetTexture(kLight, Pid._OutL, v.gL);
            if ((skipKernels & 2) == 0) voxelCS.Dispatch(kLight, (lx + 3) / 4, (ly + 3) / 4, (lz + 3) / 4);
            int cx = (v.nx + 7) / 8, cy = (v.ny + 7) / 8, cz = (v.nz + 7) / 8;
            Vector4 coarseN = new Vector4(cx, cy, cz, 0f);
            voxelCS.SetVector(Pid._CoarseN, coarseN);
            voxelCS.SetTexture(kCoarse, Pid._GridA, v.gA);
            voxelCS.SetTexture(kCoarse, Pid._OutC, v.gC);
            if ((skipKernels & 4) == 0) voxelCS.Dispatch(kCoarse, cx, cy, cz);   // one thread group per block
            v.mat.SetVector(Pid._CoarseN, coarseN);
            v.mat.SetVector(Pid._BlockSize, new Vector4(S.x / v.nx * 8f, S.y / v.ny * 8f, S.z / v.nz * 8f, 0f));
            BakeJet(v);
        }

        // Jet grid: the region of the narrow jet at the nozzle (where the volume's grid is far too coarse) baked finely in
        // a box along the jet axis; the heavy rays sample it there instead of evaluating all elements per step.
        void BakeJet(Volume v)
        {
            if (v.fineR <= 0f || kBakeJet < 0) { if (v.gJA != null) KillJet(v); return; }
            Vector3 a = v.fineA - v.boxC, b = v.fineB - v.boxC;   // box space
            float rj = v.fineR * 1.5f + 0.5f;                     // the region where the jet grid counts (densAt)
            Vector3 ax = b - a;
            float L = ax.magnitude;
            Vector3 w = L > 1e-3f ? ax / L : Vector3.up;
            Vector3 u = Vector3.Cross(w, Mathf.Abs(w.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 vv = Vector3.Cross(w, u);
            float ext = 2f * rj, len = L + 2f * rj;
            float cell = Mathf.Max(v.fineStep * 1.25f, Mathf.Pow(ext * ext * len / (MaxCellsJet * Quality.jetCellScale), 1f / 3f), 0.04f);
            int x = Cells(ext, cell), z = Cells(len, cell);
            bool re = v.gJA == null || x > v.jx || z > v.jz || x < v.jx * 0.6f || z < v.jz * 0.6f;
            if (re)
            {
                long tr0 = Now();
                statRealloc++;
                KillJet(v);
                // (the jet grid fills its whole allocation: any size the hysteresis above would keep fits)
                int xm = Mathf.FloorToInt(x / 0.6f), zm = Mathf.FloorToInt(z / 0.6f);
                GridSet g = TakeSet(true, x, x, z, xm, xm, zm);
                if (g != null && g.x == g.y) { v.gJA = g.a; v.gJB = g.b; v.jx = g.x; v.jy = g.y; v.jz = g.z; }
                else
                {
                    if (g != null) GiveSet(g);
                    v.jx = x; v.jy = x; v.jz = z;
                    v.gJA = Grid(x, x, z, "PlumeFX jet grid A", RenderTextureFormat.ARGBHalf);
                    v.gJB = Grid(x, x, z, "PlumeFX jet grid B", RenderTextureFormat.ARGB32);
                }
                v.mat.SetTexture(Pid._JetA, v.gJA);
                v.mat.SetTexture(Pid._JetB, v.gJB);
                pRealloc += Now() - tr0;
            }
            // the cells cover a little more than the region (one cell around it: trilinear filtering at its edge)
            float cx = ext / (v.jx - 2f), cz = len / (v.jz - 2f);
            ext += 2f * cx; len += 2f * cz;
            Vector3 O = a - w * (rj + cz) - u * (rj + cx) - vv * (rj + cx);
            Vector3 U = u * ext, V = vv * ext, W = w * len;
            voxelCS.SetVector(Pid._JetO, O);
            voxelCS.SetVector(Pid._JetU, U);
            voxelCS.SetVector(Pid._JetV, V);
            voxelCS.SetVector(Pid._JetW, W);
            voxelCS.SetVector(Pid._JetN, new Vector4(v.jx, v.jy, v.jz, 0f));
            voxelCS.SetTexture(kBakeJet, Pid._NoiseTex, noiseTex);
            voxelCS.SetTexture(kBakeJet, Pid._OutA, v.gJA);
            voxelCS.SetTexture(kBakeJet, Pid._OutB, v.gJB);
            if ((skipKernels & 8) == 0) voxelCS.Dispatch(kBakeJet, (v.jx + 7) / 8, (v.jy + 7) / 8, (v.jz + 3) / 4);
            v.mat.SetVector(Pid._JetO, O);
            v.mat.SetVector(Pid._JetUi, U / U.sqrMagnitude);
            v.mat.SetVector(Pid._JetVi, V / V.sqrMagnitude);
            v.mat.SetVector(Pid._JetWi, W / W.sqrMagnitude);
        }

        // ---------- drawing: command buffer on the camera, reduced resolution ----------
        // Per camera and frame (recorded right before the camera culls, when all transforms are final): scene depth into
        // a small buffer; every visible volume over its screen rectangle into a small colour buffer and a buffer with the
        // depth of the smoke (far to near, premultiplied); temporal: averaged with the reprojected history of the earlier
        // frames; then upsampled by depth onto the image after the transparent objects.
        public Material compMat;
        public bool drawSmoke = true;     // viewer measurement: false = the scene without the smoke
        readonly Dictionary<Camera, CamState> cams = new Dictionary<Camera, CamState>();
        readonly List<Volume> drawList = new List<Volume>();
        readonly RenderTargetIdentifier[] mrt = new RenderTargetIdentifier[2];
        static readonly int idLow = Shader.PropertyToID("_PFXLow"), idLowZ = Shader.PropertyToID("_PFXLowZ"), idDepth = Shader.PropertyToID("_PFXDepth"),
            idDepthPrev = Shader.PropertyToID("_PFXDepthPrev"), idHist = Shader.PropertyToID("_PFXHist"), idW2O = Shader.PropertyToID("_PFXW2O"),
            idCamPos = Shader.PropertyToID("_PFXCamPos"), idCamRight = Shader.PropertyToID("_PFXCamRight"), idCamUp = Shader.PropertyToID("_PFXCamUp"),
            idCamFwd = Shader.PropertyToID("_PFXCamFwd"), idProj = Shader.PropertyToID("_PFXProj"), idPix = Shader.PropertyToID("_PFXPix"),
            idRect = Shader.PropertyToID("_PFXRect"), idLowTS = Shader.PropertyToID("_PFXLowTS"), idTemporal = Shader.PropertyToID("_PFXTemporal"),
            idReproj = Shader.PropertyToID("_PFXReproj"), idPrevPos = Shader.PropertyToID("_PFXPrevPos"), idPrevFwd = Shader.PropertyToID("_PFXPrevFwd"),
            idTResolve = Shader.PropertyToID("_PFXTResolve");

        // Temporal accumulation: the lean pass samples each ray with larger steps, offset per pixel and frame; the history of
        // the camera averages the frames (the jet and flame pixels keep fine steps and take no history).
        public static float TemporalStep = 2.5f;      // steps in the smoke: this much larger per frame
        public static float TemporalAirStep = 1.0f;   // steps through air between the smoke (larger ones left a grain in thin haze)
        public static float TemporalWeight = 0.2f;    // share of this frame in the result (about the last five frames)
        public static float TemporalClip = 1.5f;      // the history may lie this many standard deviations off the pixels around it

        sealed class CamState
        {
            public CommandBuffer cb;
            public RenderTexture[] hist = new RenderTexture[2], depth = new RenderTexture[2];
            public int cur, w, h, n, lastFrame = -100;
            public bool valid;                // the history of the last frame can be used
            public Matrix4x4 prevVP;          // last frame: world -> clip space (OpenGL convention)
            public double[] prevB = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };   // last frame: the body's local -> world (double: see Record)
            public Vector3 prevPos, prevFwd;  // last frame: camera position and direction (world of that frame)
        }

        public void AddCamera(Camera cam)
        {
            if (cam == null || cams.ContainsKey(cam)) return;
            CamState cs = new CamState();
            cs.cb = new CommandBuffer();
            cs.cb.name = "PlumeFX smoke";
            cam.AddCommandBuffer(CameraEvent.AfterForwardAlpha, cs.cb);
            cams[cam] = cs;
        }

        public bool HasCamera(Camera cam) { return cam != null && cams.ContainsKey(cam); }

        public void RemoveCameras()
        {
            foreach (KeyValuePair<Camera, CamState> kv in cams)
            {
                if (kv.Key != null) kv.Key.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, kv.Value.cb);
                kv.Value.cb.Release();
                ReleaseBuffers(kv.Value);
            }
            cams.Clear();
        }

        // start the temporal history again (preview stills: the frames before belong to another moment)
        public void ResetHistory() { foreach (CamState cs in cams.Values) cs.valid = false; }
        public void ResetHistory(Camera cam) { CamState cs; if (cam != null && cams.TryGetValue(cam, out cs)) cs.valid = false; }

        static void ReleaseBuffers(CamState cs)
        {
            for (int i = 0; i < 2; i++) { Kill(cs.hist[i]); Kill(cs.depth[i]); cs.hist[i] = null; cs.depth[i] = null; }
            cs.valid = false;
        }

        static RenderTexture Buffer2D(int w, int h, RenderTextureFormat f, FilterMode fm, string name)
        {
            RenderTexture rt = new RenderTexture(w, h, 0, f, RenderTextureReadWrite.Linear);
            rt.name = name;
            rt.useMipMap = false;
            rt.wrapMode = TextureWrapMode.Clamp;
            rt.filterMode = fm;
            rt.Create();
            return rt;
        }

        static bool Lost(RenderTexture rt) { return rt == null || !rt.IsCreated(); }

        // 4x4 matrices in double (row-major) for the reprojection
        static double[] M2D(Matrix4x4 m)
        {
            double[] d = new double[16];
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) d[r * 4 + c] = m[r, c];
            return d;
        }

        static Matrix4x4 D2M(double[] d)
        {
            Matrix4x4 m = new Matrix4x4();
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) m[r, c] = (float)d[r * 4 + c];
            return m;
        }

        static double[] Mul(double[] a, double[] b)
        {
            double[] o = new double[16];
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                {
                    double sum = 0.0;
                    for (int k = 0; k < 4; k++) sum += a[r * 4 + k] * b[k * 4 + c];
                    o[r * 4 + c] = sum;
                }
            return o;
        }

        // inverse of an affine matrix (last row 0 0 0 1): inverse of the 3x3 part, translation -inv * t
        static double[] Inv(double[] m)
        {
            double a = m[0], b = m[1], c = m[2], d = m[4], e = m[5], f = m[6], g = m[8], h = m[9], i = m[10];
            double A = e * i - f * h, B = -(d * i - f * g), C = d * h - e * g;
            double det = a * A + b * B + c * C;
            double k = Math.Abs(det) > 1e-30 ? 1.0 / det : 0.0;
            double[] o = new double[16];
            o[0] = A * k; o[1] = -(b * i - c * h) * k; o[2] = (b * f - c * e) * k;
            o[4] = B * k; o[5] = (a * i - c * g) * k; o[6] = -(a * f - c * d) * k;
            o[8] = C * k; o[9] = -(a * h - b * g) * k; o[10] = (a * e - b * d) * k;
            double tx = m[3], ty = m[7], tz = m[11];
            o[3] = -(o[0] * tx + o[1] * ty + o[2] * tz);
            o[7] = -(o[4] * tx + o[5] * ty + o[6] * tz);
            o[11] = -(o[8] * tx + o[9] * ty + o[10] * tz);
            o[15] = 1.0;
            return o;
        }

        static Vector3 Pt(double[] m, Vector3 p)
        {
            return new Vector3((float)(m[0] * p.x + m[1] * p.y + m[2] * p.z + m[3]), (float)(m[4] * p.x + m[5] * p.y + m[6] * p.z + m[7]), (float)(m[8] * p.x + m[9] * p.y + m[10] * p.z + m[11]));
        }

        static Vector3 Dir(double[] m, Vector3 v)
        {
            return new Vector3((float)(m[0] * v.x + m[1] * v.y + m[2] * v.z), (float)(m[4] * v.x + m[5] * v.y + m[6] * v.z), (float)(m[8] * v.x + m[9] * v.y + m[10] * v.z)).normalized;
        }

        // the box on the screen (uv from the bottom left); false if it lies outside the view; the whole screen if a corner
        // lies behind the camera or right in front of it
        static bool ScreenRect(Volume v, Matrix4x4 VP, out Vector4 r)
        {
            r = new Vector4(0f, 0f, 1f, 1f);
            Matrix4x4 M = VP * v.go.transform.localToWorldMatrix;
            float x0 = 1e9f, y0 = 1e9f, x1 = -1e9f, y1 = -1e9f;
            for (int i = 0; i < 8; i++)
            {
                Vector4 c = M * new Vector4((i & 1) != 0 ? 0.5f : -0.5f, (i & 2) != 0 ? 0.5f : -0.5f, (i & 4) != 0 ? 0.5f : -0.5f, 1f);
                if (c.w < 0.05f) return true;
                float ix = c.x / c.w, iy = c.y / c.w;
                x0 = Mathf.Min(x0, ix); x1 = Mathf.Max(x1, ix); y0 = Mathf.Min(y0, iy); y1 = Mathf.Max(y1, iy);
            }
            if (x1 < -1f || x0 > 1f || y1 < -1f || y0 > 1f) return false;
            r = new Vector4(x0 * 0.5f + 0.5f, y0 * 0.5f + 0.5f, x1 * 0.5f + 0.5f, y1 * 0.5f + 0.5f);
            return true;
        }

        // ScreenRect for a box on the body: VPB = view-projection x the body's local->world; the box from its centre and size
        static bool ScreenRectL(Volume v, Matrix4x4 VPB, out Vector4 r)
        {
            r = new Vector4(0f, 0f, 1f, 1f);
            Vector3 c = v.drawC, h = v.boxS * 0.5f;
            Vector4 cc = VPB * new Vector4(c.x, c.y, c.z, 1f);
            Vector4 ex = VPB.GetColumn(0) * h.x, ey = VPB.GetColumn(1) * h.y, ez = VPB.GetColumn(2) * h.z;
            float x0 = 1e9f, y0 = 1e9f, x1 = -1e9f, y1 = -1e9f;
            for (int i = 0; i < 8; i++)
            {
                Vector4 q = cc + ((i & 1) != 0 ? ex : -ex) + ((i & 2) != 0 ? ey : -ey) + ((i & 4) != 0 ? ez : -ez);
                if (q.w < 0.05f) return true;
                float ix = q.x / q.w, iy = q.y / q.w;
                x0 = Mathf.Min(x0, ix); x1 = Mathf.Max(x1, ix); y0 = Mathf.Min(y0, iy); y1 = Mathf.Max(y1, iy);
            }
            if (x1 < -1f || x0 > 1f || y1 < -1f || y0 > 1f) return false;
            r = new Vector4(x0 * 0.5f + 0.5f, y0 * 0.5f + 0.5f, x1 * 0.5f + 0.5f, y1 * 0.5f + 0.5f);
            return true;
        }

        // world -> box space of a box on the body (as its transform's worldToLocalMatrix): (Bi x p - centre) / size
        static Matrix4x4 BoxW2O(Volume v, Matrix4x4 Bi)
        {
            Vector3 c = v.drawC, s = v.boxS;
            float ix = 1f / s.x, iy = 1f / s.y, iz = 1f / s.z;
            Matrix4x4 m = Bi;
            m.m00 *= ix; m.m01 *= ix; m.m02 *= ix; m.m03 = (Bi.m03 - c.x) * ix;
            m.m10 *= iy; m.m11 *= iy; m.m12 *= iy; m.m13 = (Bi.m13 - c.y) * iy;
            m.m20 *= iz; m.m21 *= iz; m.m22 *= iz; m.m23 = (Bi.m23 - c.z) * iz;
            return m;
        }

        void OnPreCull(Camera cam)
        {
            CamState cs;
            if (cam == null || !cams.TryGetValue(cam, out cs)) return;
            long t0 = Now();
            try { Record(cam, cs); }
            finally { pCull += Now() - t0; }
        }

        void Record(Camera cam, CamState cs)
        {
            CommandBuffer cb = cs.cb;
            cb.Clear();
            if (!drawSmoke || compMat == null) { cs.valid = false; return; }
            Transform ct = cam.transform;
            Matrix4x4 P = cam.projectionMatrix;
            Matrix4x4 VP = P * cam.worldToCameraMatrix;
            drawList.Clear();
            Vector3 cp = ct.position;
            // the boxes hang on the body with their local centre and size (SetBox): their matrices follow from the body's,
            // without asking each volume's transform (native calls: with hundreds of trail sections they added up)
            Matrix4x4 B = bodyT != null ? bodyT.localToWorldMatrix : Matrix4x4.identity;
            Matrix4x4 Bi = bodyT != null ? bodyT.worldToLocalMatrix : Matrix4x4.identity;
            Matrix4x4 VPB = VP * B;
            Vector3 cpL = Bi.MultiplyPoint3x4(cp);
            foreach (Volume v in volumes)
            {
                if (v.dead || !v.visible || v.go == null) continue;
                bool onBody = ReferenceEquals(v.parentT, bodyT);
                v.drawC = v.boxC + v.driftV * v.sinceUT;   // carried on with its drift since the last rebuild
                if (!(onBody ? ScreenRectL(v, VPB, out v.rect) : ScreenRect(v, VP, out v.rect))) continue;
                v.sortD = onBody ? (v.drawC - cpL).sqrMagnitude : (v.go.transform.position - cp).sqrMagnitude;
                drawList.Add(v);
            }
            if (drawList.Count == 0) { cs.valid = false; return; }
            drawList.Sort((a, b) => b.sortD.CompareTo(a.sortD));   // far first
            float sc = Quality.resolution;
            int blk = Mathf.Clamp(Mathf.RoundToInt(1f / sc), 1, 4);
            int w = Mathf.Max(1, (cam.pixelWidth + blk - 1) / blk), h = Mathf.Max(1, (cam.pixelHeight + blk - 1) / blk);
            bool temporal = Cfg.temporal && SystemInfo.supportedRenderTargetCount >= 2;

            // persistent buffers per camera: scene depth (this and the last frame) and the history
            if (w != cs.w || h != cs.h || Lost(cs.depth[0]) || Lost(cs.depth[1]) || (temporal && (Lost(cs.hist[0]) || Lost(cs.hist[1]))))
            {
                ReleaseBuffers(cs);
                cs.w = w; cs.h = h;
                for (int i = 0; i < 2; i++)
                {
                    cs.depth[i] = Buffer2D(w, h, RenderTextureFormat.RFloat, FilterMode.Point, "PlumeFX depth " + i);
                    if (temporal) cs.hist[i] = Buffer2D(w, h, RenderTextureFormat.ARGBHalf, FilterMode.Bilinear, "PlumeFX history " + i);
                }
            }
            int cur = 1 - cs.cur, prev = cs.cur;
            // the history only from the frame right before (not after a pause of this camera or a jump of the view)
            int fc = Time.frameCount;
            if (fc - cs.lastFrame > 2) cs.valid = false;
            cs.lastFrame = fc;
            // The smoke hangs on the body: a point of this frame's world was at D x in the last frame's world, D = last body
            // local->world x (this body local->world)^-1. Composed in double: the body's centre is hundreds of km away, in
            // float the translation lost centimetres, which near the camera moved the history by pixels (grain in haze).
            double[] bNow = M2D(bodyT != null ? bodyT.localToWorldMatrix : Matrix4x4.identity);
            double[] D = Mul(cs.prevB, Inv(bNow));
            double[] Di = Inv(D);
            Vector3 prevPosNow = Pt(Di, cs.prevPos);   // the last camera position in this frame's world
            if ((prevPosNow - cp).sqrMagnitude > 2000f * 2000f) cs.valid = false;

            compMat.SetFloat("_PFXBlock", blk);
            compMat.SetFloat("_PFXDepthK", 12f);
            cb.Blit(Texture2D.whiteTexture, cs.depth[cur], compMat, 0);
            cb.SetGlobalTexture(idDepth, cs.depth[cur]);
            cb.GetTemporaryRT(idLow, w, h, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);
            cb.GetTemporaryRT(idLowZ, w, h, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);
            mrt[0] = new RenderTargetIdentifier(idLow);
            mrt[1] = new RenderTargetIdentifier(idLowZ);
            cb.SetRenderTarget(mrt, mrt[0]);
            cb.ClearRenderTarget(false, true, Color.clear);
            cb.SetGlobalVector(idCamPos, cp);
            cb.SetGlobalVector(idCamRight, ct.right);
            cb.SetGlobalVector(idCamUp, ct.up);
            cb.SetGlobalVector(idCamFwd, ct.forward);
            cb.SetGlobalVector(idProj, new Vector4(1f / P.m00, 1f / P.m11, P.m02, P.m12));
            cb.SetGlobalFloat(idPix, 2f / (Mathf.Abs(P.m11) * h));   // size of a small pixel per metre of distance
            pixK = 2f / (Mathf.Abs(P.m11) * Mathf.Max(cam.pixelHeight, 1));   // (a screen pixel: steps must not show there)
            cb.SetGlobalVector(idLowTS, new Vector4(1f / w, 1f / h, w, h));
            cb.SetGlobalVector(idTemporal, new Vector4(TemporalStep * Quality.temporalScale, (float)((cs.n * 0.6180339887) % 1.0), temporal ? 1f + cs.n % 64 : 0f, TemporalAirStep));
            float px = 2f / w, py = 2f / h;   // the rectangle two small pixels larger (filtering, rounding)
            foreach (Volume v in drawList)
            {
                Vector4 r = v.rect;
                r = new Vector4(Mathf.Clamp01(r.x - px), Mathf.Clamp01(r.y - py), Mathf.Clamp01(r.z + px), Mathf.Clamp01(r.w + py));
                cb.SetGlobalMatrix(idW2O, ReferenceEquals(v.parentT, bodyT) ? BoxW2O(v, Bi) : v.go.transform.worldToLocalMatrix);
                cb.SetGlobalVector(idRect, r);
                cb.DrawProcedural(Matrix4x4.identity, v.mat, 0, MeshTopology.Triangles, 6);                  // lean: rays far from jet and flames
                if (v.heavy) cb.DrawProcedural(Matrix4x4.identity, v.mat, 2, MeshTopology.Triangles, 6);     // the others, with jet and flames
            }
            if (temporal)
            {
                cb.SetGlobalMatrix(idReproj, D2M(Mul(M2D(cs.prevVP), D)));
                cb.SetGlobalVector(idPrevPos, prevPosNow);
                cb.SetGlobalVector(idPrevFwd, Dir(Di, cs.prevFwd));
                cb.SetGlobalVector(idTResolve, new Vector4(TemporalWeight, TemporalClip, cs.valid ? 1f : 0f, 0f));
                cb.SetGlobalTexture(idHist, cs.hist[prev]);
                cb.SetGlobalTexture(idDepthPrev, cs.depth[prev]);
                cb.Blit(Texture2D.whiteTexture, cs.hist[cur], compMat, 2);
                cb.Blit(cs.hist[cur], BuiltinRenderTextureType.CameraTarget, compMat, 1);
            }
            else cb.Blit(idLow, BuiltinRenderTextureType.CameraTarget, compMat, 1);
            cb.ReleaseTemporaryRT(idLow);
            cb.ReleaseTemporaryRT(idLowZ);
            // for the next frame
            cs.prevVP = VP;
            cs.prevB = bNow;
            cs.prevPos = cp;
            cs.prevFwd = ct.forward;
            cs.valid = temporal;
            cs.cur = cur;
            cs.n++;
        }

        // The graphics driver compiles a shader when it is first used: for the ray march that took ~0.2 s and came as a
        // hitch at ignition. Use every pass and kernel once on tiny buffers now (scene start).
        public void Prewarm()
        {
            if (compMat == null || mat == null) return;
            Material m = new Material(mat);
            RenderTexture gA = null, gB = null, gL = null, gC = null, sh = null;
            CommandBuffer cb = new CommandBuffer();
            cb.name = "PlumeFX prewarm";
            try
            {
                gA = Grid(8, 8, 8, "PlumeFX prewarm A", RenderTextureFormat.ARGBHalf);
                gB = Grid(8, 8, 8, "PlumeFX prewarm B", RenderTextureFormat.ARGB32);
                gL = Grid(8, 8, 8, "PlumeFX prewarm L", RenderTextureFormat.ARGB32);
                gC = Grid(1, 1, 1, "PlumeFX prewarm C", RenderTextureFormat.RHalf);
                m.SetTexture("_GridA", gA); m.SetTexture("_GridB", gB); m.SetTexture("_GridL", gL); m.SetTexture("_GridC", gC);
                m.SetFloat("_Count", 0f); m.SetFloat("_FlameN", 0f); m.SetFloat("_FineR", 0f);
                m.SetVector("_BoxMin", new Vector4(-0.5f, -0.5f, -0.5f, 0f)); m.SetVector("_BoxMax", new Vector4(0.5f, 0.5f, 0.5f, 0f));
                m.SetVector("_BoxSize", Vector4.one); m.SetVector("_BoxInv", Vector4.one); m.SetVector("_GridMaxUV", Vector4.one);
                m.SetVector("_CoarseN", new Vector4(1f, 1f, 1f, 0f)); m.SetVector("_BlockSize", Vector4.one);
                if (voxelCS != null && kBake >= 0)
                {
                    voxelCS.SetFloat(Pid._Count, 0f);
                    voxelCS.SetVector(Pid._GridN, new Vector4(8f, 8f, 8f, 0f));
                    voxelCS.SetVector(Pid._LightN, new Vector4(8f, 8f, 8f, 0f));
                    voxelCS.SetVector(Pid._CoarseN, new Vector4(1f, 1f, 1f, 0f));
                    voxelCS.SetTexture(kBake, Pid._NoiseTex, noiseTex);
                    voxelCS.SetTexture(kBake, Pid._OutA, gA);
                    voxelCS.SetTexture(kBake, Pid._OutB, gB);
                    voxelCS.Dispatch(kBake, 1, 1, 2);
                    voxelCS.SetTexture(kLight, Pid._GridA, gA);
                    voxelCS.SetTexture(kLight, Pid._OutL, gL);
                    voxelCS.Dispatch(kLight, 2, 2, 2);
                    voxelCS.SetTexture(kCoarse, Pid._GridA, gA);
                    voxelCS.SetTexture(kCoarse, Pid._OutC, gC);
                    voxelCS.Dispatch(kCoarse, 1, 1, 1);
                    if (kBakeJet >= 0)
                    {
                        voxelCS.SetVector(Pid._JetO, new Vector4(-0.5f, -0.5f, -0.5f, 0f));
                        voxelCS.SetVector(Pid._JetU, new Vector4(1f, 0f, 0f, 0f));
                        voxelCS.SetVector(Pid._JetV, new Vector4(0f, 1f, 0f, 0f));
                        voxelCS.SetVector(Pid._JetW, new Vector4(0f, 0f, 1f, 0f));
                        voxelCS.SetVector(Pid._JetN, new Vector4(8f, 8f, 8f, 0f));
                        voxelCS.SetTexture(kBakeJet, Pid._NoiseTex, noiseTex);
                        voxelCS.SetTexture(kBakeJet, Pid._OutA, gA);
                        voxelCS.SetTexture(kBakeJet, Pid._OutB, gB);
                        voxelCS.Dispatch(kBakeJet, 1, 1, 2);
                    }
                }
                m.SetTexture("_JetA", gA); m.SetTexture("_JetB", gB);
                const int N = 16;
                int idD = Shader.PropertyToID("_PFXPrewarmD"), idH = Shader.PropertyToID("_PFXPrewarmH"), idO = Shader.PropertyToID("_PFXPrewarmO");
                cb.GetTemporaryRT(idD, N, N, 0, FilterMode.Point, RenderTextureFormat.RFloat);
                cb.GetTemporaryRT(idH, N, N, 0, FilterMode.Bilinear, RenderTextureFormat.ARGBHalf);
                cb.GetTemporaryRT(idO, N, N, 0, FilterMode.Point, RenderTextureFormat.ARGB32);
                cb.GetTemporaryRT(idLow, N, N, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);
                cb.GetTemporaryRT(idLowZ, N, N, 0, FilterMode.Point, RenderTextureFormat.ARGBHalf);
                cb.Blit(Texture2D.whiteTexture, idD, compMat, 0);
                cb.SetGlobalTexture(idDepth, idD);
                cb.SetGlobalTexture(idDepthPrev, idD);
                cb.SetGlobalTexture(idHist, idH);
                mrt[0] = new RenderTargetIdentifier(idLow);
                mrt[1] = new RenderTargetIdentifier(idLowZ);
                cb.SetRenderTarget(mrt, mrt[0]);
                cb.ClearRenderTarget(false, true, Color.clear);
                cb.SetGlobalVector(idRect, new Vector4(0f, 0f, 1f, 1f));
                cb.SetGlobalMatrix(idW2O, Matrix4x4.identity);
                cb.SetGlobalVector(idLowTS, new Vector4(1f / N, 1f / N, N, N));
                cb.SetGlobalVector(idTemporal, new Vector4(TemporalStep, 0f, 1f, TemporalAirStep));
                cb.DrawProcedural(Matrix4x4.identity, m, 0, MeshTopology.Triangles, 6);
                cb.DrawProcedural(Matrix4x4.identity, m, 2, MeshTopology.Triangles, 6);
                cb.SetGlobalVector(idTResolve, new Vector4(TemporalWeight, TemporalClip, 1f, 0f));
                cb.Blit(Texture2D.whiteTexture, idH, compMat, 2);
                cb.Blit(idH, idO, compMat, 1);
                // the shadow caster as drawn for the sun's shadow map
                sh = new RenderTexture(N, N, 16, RenderTextureFormat.Depth);
                sh.Create();
                cb.SetRenderTarget(sh);
                cb.ClearRenderTarget(true, false, Color.clear);
                cb.EnableShaderKeyword("SHADOWS_DEPTH");
                if (cube != null) cb.DrawMesh(cube, Matrix4x4.identity, m, 0, 1);
                cb.DisableShaderKeyword("SHADOWS_DEPTH");
                cb.ReleaseTemporaryRT(idD); cb.ReleaseTemporaryRT(idH); cb.ReleaseTemporaryRT(idO);
                cb.ReleaseTemporaryRT(idLow); cb.ReleaseTemporaryRT(idLowZ);
                Graphics.ExecuteCommandBuffer(cb);
            }
            catch (Exception e) { Debug.Log("[PlumeFX] prewarm failed: " + e.Message); }
            finally
            {
                cb.Release();
                Kill(m); Kill(gA); Kill(gB); Kill(gL); Kill(gC); Kill(sh);
            }
        }

        static void Kill(UnityEngine.Object o)
        {
            if (o == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(o); else UnityEngine.Object.DestroyImmediate(o);
        }

        public void Clear()
        {
            foreach (Volume v in volumes) { Kill(v.go); Kill(v.mat); KillGrids(v); }
            volumes.Clear();
            plumes.Clear();
            foreach (GridSet g in gridPool) FreeSet(g);
            gridPool.Clear();
        }

        public void Dispose()
        {
            Camera.onPreCull -= OnPreCull;
            RemoveCameras();
            Clear();
            Kill(mat);
            Kill(compMat);
        }

        // ---------- noise ----------
        // Tileable 3D noise: mix of value noise (fbm) and inverted Worley (cloudy billows)
        public static float NoiseMean = 0.59f;   // mean of the noise texture (displacement of the cloud without drift)

        public static Texture3D MakeNoise(int N)
        {
            System.Random rng = new System.Random(1234);
            int G = 8;
            float[] lat = new float[G * G * G];
            for (int i = 0; i < lat.Length; i++) lat[i] = (float)rng.NextDouble();
            int C = 6;
            Vector3[] fp = new Vector3[C * C * C];
            for (int i = 0; i < fp.Length; i++) fp[i] = new Vector3((float)rng.NextDouble(), (float)rng.NextDouble(), (float)rng.NextDouble());
            byte[] nb = new byte[N * N * N];
            double sum = 0.0;
            for (int z = 0; z < N; z++)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        float u = (float)x / N, v = (float)y / N, w = (float)z / N;
                        float val = 0f, amp = 0.5f; int f = 1;
                        for (int o = 0; o < 3; o++) { val += amp * ValueNoise(lat, G, u * G * f, v * G * f, w * G * f); amp *= 0.5f; f *= 2; }
                        val /= 0.875f;
                        float wor = 1f - Mathf.Clamp01(Worley(fp, C, u * C, v * C, w * C) * 1.4f);
                        float n = Mathf.Clamp01(wor * 0.65f + val * 0.5f - 0.05f);
                        nb[x + N * (y + N * z)] = (byte)(n * 255f);
                        sum += n;
                    }
            NoiseMean = (float)(sum / nb.Length);
            // R = noise; G and B = copies shifted against each other: one fetch gives a displacement vector (ground cloud)
            Color32[] px = new Color32[N * N * N];
            int sg = N / 3, sb = (2 * N) / 5;
            for (int z = 0; z < N; z++)
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        byte r = nb[x + N * (y + N * z)];
                        byte g = nb[(x + sg) % N + N * ((y + N / 7) % N + N * ((z + sb) % N))];
                        byte b = nb[(x + sb) % N + N * ((y + sg) % N + N * ((z + N / 5) % N))];
                        px[x + N * (y + N * z)] = new Color32(r, g, b, 255);
                    }
            // with mipmaps: the ray march filters the fine noise by the size of a pixel (no sparkle at reduced resolution)
            Texture3D t = new Texture3D(N, N, N, TextureFormat.RGBA32, true);
            t.wrapMode = TextureWrapMode.Repeat;
            t.filterMode = FilterMode.Trilinear;
            t.SetPixels32(px);
            t.Apply(true, true);
            return t;
        }

        static float ValueNoise(float[] lat, int G, float x, float y, float z)
        {
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y), z0 = Mathf.FloorToInt(z);
            float fx = x - x0, fy = y - y0, fz = z - z0;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
            float r = 0f;
            for (int k = 0; k < 2; k++) for (int j = 0; j < 2; j++) for (int i = 0; i < 2; i++)
                    {
                        int xi = ((x0 + i) % G + G) % G, yi = ((y0 + j) % G + G) % G, zi = ((z0 + k) % G + G) % G;
                        float wgt = (i == 0 ? 1 - fx : fx) * (j == 0 ? 1 - fy : fy) * (k == 0 ? 1 - fz : fz);
                        r += wgt * lat[xi + G * (yi + G * zi)];
                    }
            return r;
        }

        static float Worley(Vector3[] fp, int C, float x, float y, float z)
        {
            int cx = Mathf.FloorToInt(x), cy = Mathf.FloorToInt(y), cz = Mathf.FloorToInt(z);
            float best = 9f;
            for (int k = -1; k <= 1; k++) for (int j = -1; j <= 1; j++) for (int i = -1; i <= 1; i++)
                    {
                        int xi = cx + i, yi = cy + j, zi = cz + k;
                        int wx = ((xi % C) + C) % C, wy = ((yi % C) + C) % C, wz = ((zi % C) + C) % C;
                        Vector3 p = fp[wx + C * (wy + C * wz)] + new Vector3(xi, yi, zi);
                        float d = (p - new Vector3(x, y, z)).sqrMagnitude;
                        if (d < best) best = d;
                    }
            return Mathf.Sqrt(best);
        }

        // keep the offset in noise space wrapping (the noise tiles with period 50 per axis)
        static Vector3 Wrap50(Vector3 v)
        {
            return new Vector3(v.x - 50f * Mathf.Floor(v.x / 50f), v.y - 50f * Mathf.Floor(v.y / 50f), v.z - 50f * Mathf.Floor(v.z / 50f));
        }

        // ---------- wind (same formula as ChuteFX.SharedWind) ----------
        public static Vector3 SharedWindLocal(int bodyIndex, double ut)
        {
            float s = bodyIndex * 13.7f + 0.37f;
            float pS = Mathf.Clamp01((Mathf.PerlinNoise((float)(ut / 900.0 % 10000.0), s) - 0.2f) / 0.6f);
            float strength = Cfg.windSpeed * Mathf.Lerp(Cfg.windMin, Cfg.windMax, pS);
            float ang = Mathf.PerlinNoise((float)(ut / 1800.0 % 10000.0), s + 5.1f) * 4f * Mathf.PI;
            float gust = 0.6f + 0.8f * Mathf.PerlinNoise((float)(ut * 0.35 % 10000.0), s + 9.7f);
            return new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)) * (strength * gust);   // x = east, z = north
        }

        // wind aloft: turns and grows stronger -> the smoke trail twists over the minutes
        static Vector3 ShearWind(Vector3 w, Vector3 up, float alt)
        {
            Vector3 h = w - up * Vector3.Dot(up, w);
            if (Cfg.windShear <= 0f) return h;
            alt = Mathf.Max(alt, 0f);
            float th = alt / 7000f * Cfg.windShear;
            Vector3 hr = h * Mathf.Cos(th) + Vector3.Cross(up, h) * Mathf.Sin(th);
            return hr * (1f + Mathf.Min(alt / 5000f, 2.5f) * Cfg.windShear);
        }

        // ---------- volumes ----------
        Volume NewVolume(SmokeType t)
        {
            if (Cfg.maxVolumes > 0 && volumes.Count >= Cfg.maxVolumes)
            {
                int victim = -1;
                for (int i = 0; i < volumes.Count && victim < 0; i++) if (!volumes[i].open && volumes[i].cloud == null && !volumes[i].dead) victim = i;   // oldest column sections first
                for (int i = 0; i < volumes.Count && victim < 0; i++) if (!volumes[i].open && !volumes[i].dead) victim = i;
                if (victim >= 0) { Unlink(volumes[victim]); Kill(volumes[victim].go); Kill(volumes[victim].mat); KillGrids(volumes[victim]); volumes.RemoveAt(victim); }
                if (volumes.Count >= Cfg.maxVolumes) return null;
            }
            Volume v = new Volume();
            v.id = nextId++;
            v.type = t;
            v.growth = t.growth;
            v.noiseSeed = new Vector3(UnityEngine.Random.value, UnityEngine.Random.value, UnityEngine.Random.value) * 10f;
            v.go = new GameObject("PlumeFX_Smoke");
            v.go.layer = 0;
            if (bodyT != null) v.go.transform.SetParent(bodyT, false);
            v.parentT = bodyT;
            v.go.AddComponent<MeshFilter>().sharedMesh = cube;
            v.mat = new Material(mat);
            v.mr = v.go.AddComponent<MeshRenderer>();
            v.mr.sharedMaterial = v.mat;
            v.mr.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            v.mr.receiveShadows = false;
            v.mr.enabled = false;
            volumes.Add(v);
            return v;
        }

        static void Unlink(Volume v)
        {
            if (v.prevSec != null) v.prevSec.nextSec = v.nextSec;
            if (v.nextSec != null) v.nextSec.prevSec = v.prevSec;
            v.prevSec = null; v.nextSec = null;
        }

        void RemoveDead()
        {
            for (int i = volumes.Count - 1; i >= 0; i--)
            {
                Volume v = volumes[i];
                if (!v.dead) continue;
                Unlink(v);
                Kill(v.go);
                Kill(v.mat);
                KillGrids(v);
                volumes.RemoveAt(i);
            }
        }

        public void BeginFrame()
        {
            glows.Clear();
            foreach (Plume p in plumes.Values) p.touched = false;
            foreach (Volume v in volumes) { v.flames.Clear(); v.fineR = 0f; v.host = false; }
        }

        // the next section of the column: it takes over the last two points of the previous one (their segment is shared and
        // crossfaded) and starts with the new head
        Volume NextSection(Plume pl, Volume old, SmokeType ty, Pt head)
        {
            Pt carry = (old != null && old.pts.Count > 0) ? old.pts[old.pts.Count - 1] : null;
            Pt carry2 = (old != null && old.pts.Count > 1) ? old.pts[old.pts.Count - 2] : null;
            if (old != null && carry2 != null) old.fadeEnd = true;
            if (old != null) old.open = false;
            Volume vol = NewVolume(ty);
            pl.column = vol;
            if (vol == null) return null;
            vol.owner = pl;
            vol.anchored = true;
            vol.anchorL = old != null ? old.anchorL : pl.anchorL;   // same pattern across the section boundary
            if (old != null && carry2 != null) { old.nextSec = vol; vol.prevSec = old; }
            if (old != null) { vol.hx = old.ax; vol.hy = old.ay; vol.hz = old.az; }   // its grids: as large as the last head grew
            if (carry2 != null) { vol.pts.Add(carry2.Clone()); vol.fadeStart = true; }
            if (carry != null) vol.pts.Add(carry.Clone());
            vol.pts.Add(head);
            return vol;
        }

        Pt MakePt(Vector3 pL, float r0, float dens, float squash, SmokeType t)
        {
            Pt p = new Pt();
            p.pos = pL;
            p.r0 = r0;
            p.rVar = UnityEngine.Random.Range(0.75f, 1.3f);
            p.dens0 = dens;
            p.squash = squash;
            p.rise = t.rise;
            p.drag = 1.0f;
            p.rMin = surfaceRadius != null ? surfaceRadius(pL) : 0f;
            // low down the trail dissolves faster (turbulence near the ground), high up it stays for a long time.
            // lifetime changes smoothly with altitude: whole stretches of the trail dissolve together (no single spheres)
            float alt = Mathf.Max(0f, pL.magnitude - p.rMin);
            p.life = t.life * (0.72f + 0.28f * Mathf.PerlinNoise(lifeSeed, alt / 1800f)) * Mathf.Lerp(0.45f, 1f, Mathf.SmoothStep(0f, 1f, (alt - 500f) / 14500f));
            return p;
        }

        // column point; born on the ground (gNear > 0): flat and slowed until the rocket is far enough above it (SimPoints)
        Pt ColumnPt(Vector3 pL, float r0, float dens, float sq, float gMul, float gNear, float rStart, float foot, float wideT, float rFootT, SmokeType t)
        {
            Pt p = MakePt(pL, r0, dens, sq, t);
            p.gMul = gMul; p.gMul0 = gMul; p.sq0 = sq; p.gNear = gNear; p.rStart = rStart;
            p.foot = foot; p.wideT = wideT; p.rFootT = rFootT;
            return p;
        }

        // late spreading: after the first minute the trail slowly widens and thins out
        public static float LateSpread(float age) { return 1f + Mathf.Max(0f, age - 45f) / 90f; }

        // billows start small and swell, then the cloud keeps growing slowly
        public static float Radius(Pt p, float growth)
        {
            float k = Mathf.SmoothStep(0f, 1f, p.age / Mathf.Max(p.ramp, 0.01f));
            float sa = Mathf.Sqrt(p.age);
            float v = Mathf.Lerp(1f, p.rVar, Mathf.SmoothStep(0f, 1f, p.age / 1.5f));
            return p.r0 * v * (p.rStart + (1f - p.rStart) * k) * (1f + growth * p.gMul * (Mathf.Min(sa, 2f) + 0.08f * Mathf.Max(sa - 2f, 0f))) * LateSpread(p.age) * p.wide;
        }

        // blazing fire jet on the ground: right behind the nozzle the smoke is thin (the jet is visible), it only gets dense
        // further back (nx = fraction of the jet length from the nozzle)
        // the firelight and the flame flicker with the boiling exhaust: smooth random signals at about 4, 9 and 16 Hz
        static float Flicker(float t, float seed)
        {
            float a = Mathf.PerlinNoise(t * 4.3f, seed) - 0.5f;
            float b = Mathf.PerlinNoise(t * 9.1f + 17.3f, seed * 1.7f + 3.1f) - 0.5f;
            float c = Mathf.PerlinNoise(t * 15.7f + 41.1f, seed * 0.6f + 7.7f) - 0.5f;
            return Mathf.Max(0.25f, 1f + Cfg.flicker * 1.6f * (a + 0.6f * b + 0.35f * c));
        }

        static float JetThin(float nx, float boostI)
        {
            return 1f - boostI * 0.15f * Mathf.Clamp01(1f - nx / 0.7f);   // the glowing exhaust stays dense (an opaque, lumpy mass as in the SLS photos)
        }

        static void SetJetPt(Pt q, Vector3 pos, float r, float dens, float lumpW, float jetW)
        {
            q.pos = pos; q.r0 = r; q.dens0 = dens; q.lumpW = lumpW; q.jetW = jetW;
            q.age = 1f; q.life = 1e9f; q.rStart = 1f; q.ramp = 0.01f; q.fadeIn = 0.01f; q.squash = 1f; q.rVar = 1f;
        }

        // ---------- emitting (one plume) ----------
        public void EmitPlume(string key, PlumeInput a, Transform bt, float dt)
        {
            Plume pl;
            if (!plumes.TryGetValue(key, out pl)) { pl = new Plume(); plumes[key] = pl; Cfg.Log("Plume " + key + " started"); }
            if (pl.idleFrames > 0)
            {
                // (summed up: at burnout some engines flicker between thrust and none every other frame)
                pl.holdN++; pl.holdMax = Mathf.Max(pl.holdMax, pl.idleFrames);
                if (Time.unscaledTime - pl.holdLogT > 5f) LogHolds(key, pl);
            }
            pl.lastIn = a;
            pl.lastBt = bt;
            pl.lastEmitT = Time.unscaledTime;
            pl.lastGameT = NowUT();
            pl.idleFrames = 0;
            // the nozzles relative to the celestial body: a held frame carries them along with the rocket (KSP moves the world
            // under the vessel, so the world positions of the last input are stale a frame later)
            pl.lastNozL.Clear();
            foreach (Vector3 n in a.nozW) pl.lastNozL.Add(bt.InverseTransformPoint(n));
            pl.lastTrenchL.Clear();
            foreach (Vector3 n in a.trenchW) pl.lastTrenchL.Add(bt.InverseTransformPoint(n));
            pl.lastEmitInL = bt.InverseTransformPoint(a.emitW);
            pl.lastDirInL = bt.InverseTransformDirection(a.dir);
            EmitPlume(pl, a, bt, dt);
        }

        void EmitPlume(Plume pl, PlumeInput a, Transform bt, float dt)
        {
            bodyT = bt;
            pl.touched = true;
            SmokeType ty = a.type;
            float rho = a.rho;
            float rhoR = rho / 1.225f;
            float densF = Mathf.Clamp(Mathf.Sqrt(Mathf.Max(0f, rhoR)), 0f, 1.3f);
            // in very thin air (~25-30 km on Kerbin) the smoke fades out softly, only the flame stays
            // (there the jet is huge and almost transparent: expensive to draw, hardly visible)
            float hiFade = Mathf.SmoothStep(0f, 1f, (densF - 0.05f) / 0.09f);
            bool thick = rho >= Cfg.densityCutoff && hiFade > 0.02f;
            float expand = Mathf.Clamp(1f / Mathf.Pow(Mathf.Max(rhoR, 0.02f), 0.333f), 1f, 4f);
            Vector3 emitW = a.emitW, dir = a.dir;
            float thr = a.thr, dEff = a.dEff, spread = a.spread, tTot = a.tTot, dMax = a.dMax;
            int nN = a.nozW.Count;
            float R = Mathf.Max(dMax * 0.5f, 0.05f);
            Vector3 emitL = bt.InverseTransformPoint(emitW);
            Vector3 dirL = bt.InverseTransformDirection(dir);

            // sizes: everything in nozzle diameters, grows in thin air (the jet expands)
            float r0 = Mathf.Max(dEff * Cfg.columnRadius * ty.size * expand, spread * 1.4f + dMax * 1.3f);   // column
            // in thin air the column starts narrower relative to its final width and widens behind the flame like a cone (it
            // used to start at 0.55 of its - there 2-4 x larger - width: a wide blunt cap right behind narrow flames)
            float xp = expand - 1f;                                          // 0 on the ground, up to 3 in thin air
            float rStartCol = 0.55f / Mathf.Pow(expand, 0.6f);
            float rHead = r0 * rStartCol;                                    // column head = end of the jet
            // fire jet: long and blazing on the ground (dense air, like a Shuttle launch), shorter and weaker with altitude.
            // The near field (smoke around the jet, handover to the column) keeps its length - the flame reaches into the column
            float fI = Mathf.Pow(Mathf.Clamp01(rhoR), 0.65f);                 // 1 on the ground, ~0.6 at 4 km, ~0.33 at 10 km, ~0.08 at 22 km
            float thrF = (0.55f + 0.45f * thr) * dMax;
            float Lf0 = Cfg.flameLength * thrF * Mathf.Sqrt(expand);          // near field as before (longer in thin air)
            // visible fire jet: long and blazing on the ground, shorter with altitude - without smoke (vacuum) only a short core
            // (the exhaust expands in thin air: the glowing plume gets longer and wider - see the flame cone in the shader)
            float Lf = (Cfg.flameLength * (0.45f + 0.55f * fI) + Cfg.flameBoost * fI) * thrF * (1f + 0.4f * (expand - 1f));
            float H = Mathf.Max(Lf0 * 1.3f + 0.5f * Mathf.Max(Lf - Lf0, 0f), dMax * 3f) + spread;   // jet length up to the handover to the column
            pl.jetH = H;
            float dens = densF * (0.4f + 0.6f * Mathf.Sqrt(thr)) * hiFade;
            float jd = dens * Cfg.jetDensity;

            if (!pl.noiseInit)
            {
                pl.noiseInit = true;
                // in the style of the ground cloud a coarser pattern (billows as large as in the cloud next to it, no fine shreds)
                pl.noiseScale = 1f / Mathf.Max(r0 * (1f + ty.growth * 4f) * 0.85f * Mathf.Lerp(1f, 1.6f, Mathf.Clamp01(Cfg.columnCloudStyle)), 1f);
                pl.extRef = r0 * (1f + ty.growth * 2f);
                pl.noiseSeed = new Vector3(UnityEngine.Random.value, UnityEngine.Random.value, UnityEngine.Random.value) * 10f;
                pl.anchorL = emitL;
                pl.jetScale = 1f / (R * 2.6f);          // fine jet pattern: billows ~ half the nozzle diameter
                pl.flameScaleR = 0.3f / R;              // flame streaks: fine across ...
                pl.flameScaleA = pl.flameScaleR * 0.2f; // ... stretched lengthwise
            }
            pl.flowSpeed = Cfg.jetFlow * dMax;
            pl.flameSpeed = 30f * R;
            // speed of the nozzle (physics steps; frames without a new step do not count)
            // (over the time since the last sample: at burnout the thrust comes and goes every other frame, and the distance
            // of two frames divided by one frame's time made the rocket twice as fast - a held flame then ran ahead of it)
            if (dt > 0f)
            {
                double ut = NowUT();
                if (pl.hasLast && ut > pl.lastVelUT)
                {
                    float span = (float)(ut - pl.lastVelUT);
                    // (only a guard against jumps, e.g. a vessel switch: orbital speeds and beyond are real - capped at
                    // 3000 m/s, a held flame fell behind a rocket at 3600 m/s)
                    Vector3 vv = (emitL - pl.lastEmitL) / span;
                    if (vv.magnitude > 20000f) vv *= 20000f / vv.magnitude;
                    float vr = Mathf.Min(vv.magnitude, 3000f);   // for the column: as before
                    pl.vRocket = pl.vValid ? Mathf.Lerp(pl.vRocket, vr, Mathf.Clamp01(span / 0.4f)) : vr;   // first measurement taken directly (ignition in flight)
                    // the velocity itself (held frames follow the flight path - along the axis they drifted sideways in
                    // a gravity turn, where the rocket points a little off its path)
                    pl.vRocketL = pl.vValid ? Vector3.Lerp(pl.vRocketL, vv, Mathf.Clamp01(span / 0.15f)) : vv;
                    pl.vValid = true;
                }
                pl.lastEmitL = emitL;
                pl.lastVelUT = ut;
                pl.hasLast = true;
            }
            pl.emitL = emitL;
            pl.dirL = dirL;

            // ground hit of the exhaust jet
            float gRange = dEff * Cfg.groundRange * (ty == SmokeType.SRB ? 1.5f : 1f) + 25f;
            float back = dMax * 4f * expand;
            Vector3 gFrom = emitW - dir * back;
            Vector3 hitW = Vector3.zero; float hitDist = 0f;
            bool hitGround = rho > 0.02f && groundHit != null && groundHit(gFrom, dir, gRange, out hitW, out hitDist);
            float gNoz = hitGround ? hitDist - back : 1e9f;   // nozzle -> ground along the jet
            // if the jet hits the ground, the near field is compressed (the smoke piles up on the pad)
            float squeeze = (hitGround && gNoz < H) ? Mathf.Clamp(gNoz * 0.95f / H, 0.06f, 1f) : 1f;

            // fire jet per nozzle, plus its glow on the smoke right around it
            pl.flames.Clear();
            float boostI = Cfg.flameBoost > 0f ? fI : 0f;
            pl.flameX = Mathf.Max(expand - 1f, 0f);
            float flick = Flicker(lastRenderTime > 0f ? lastRenderTime : 0f, pl.noiseSeed.x + pl.noiseSeed.y);
            float bright = Cfg.fire * 0.5f * (0.35f + 0.65f * thr) * (1f + Cfg.fireBoost * boostI) * (0.65f + 0.35f * fI) * Mathf.Sqrt(flick)
                           / (1f + 0.15f * Mathf.Max(expand - 1f, 0f));   // flame core (HDR), weaker higher up (and spread over the wider, translucent plume)
            pl.fireFog = Cfg.fire * (0.4f + 0.6f * thr) * (1f + 0.5f * Cfg.fireBoost * boostI) * Mathf.Sqrt(flick);
            pl.flick = flick;
            pl.flameI = boostI;
            for (int k = 0; k < nN && k < Volume.MAXF; k++)
            {
                float rk = Mathf.Max((a.nozD.Count > k ? a.nozD[k] : dMax) * 0.5f, 0.05f);
                Vector3 A = bt.InverseTransformPoint(a.nozW[k]);
                float lk = Lf * rk / R;
                pl.flames.Add(new Flame { a = A, b = A + dirL * lk, r = rk, bright = bright });
                // (along the flame and on into the smoke behind it: the hot exhaust lights the column head)
                if (Cfg.glow > 0f) glows.Add(new Glow { pos = A + dirL * (lk * 0.05f), posB = A + dirL * (lk * 1.35f), strength = Cfg.glow * thr * (1f + 1.5f * boostI) * flick, radius = rk * (3.4f + 6.5f * boostI + 2f * pl.flameX) });
            }

            // ----- near field -----
            bool split = Cfg.splitJets && nN > 1 && spread > dMax * 0.6f;
            pl.split = split;
            while (pl.vPts.Count < 3) pl.vPts.Add(new Pt());
            if (!split)
            {
                pl.nJets = 0;
                // one shared jet: starts exactly at the nozzle exit (as wide as the nozzle), widens towards the column head
                float rN = R * 1.3f + spread;   // slightly larger: the eroded, lumpy edge then lies on the nozzle rim
                for (int j = 0; j < 3; j++)
                {
                    float rr = rN + (rHead - rN) * Mathf.Pow(NX[j], 0.7f);   // widening fast right behind the nozzle, then steadily up to the column head
                    SetJetPt(pl.vPts[j], emitL + dirL * (NX[j] * H * squeeze), rr, jd * ND[j] * JetThin(NX[j], boostI), NL[j], NJ[j]);
                }
                pl.nVirt = 3;
                pl.virtCut = true;
                pl.fineA = emitL; pl.fineB = emitL + dirL * (H * squeeze); pl.fineR = rHead * 1.2f; pl.fineStep = Mathf.Clamp(R * 0.3f * Mathf.Sqrt(expand), 0.03f, 0.5f);
            }
            else
            {
                // several boosters with spacing: a jet of its own per nozzle, the jets converge on the bundle axis.
                // They are drawn in the same volume as the column (no overlap of separate volumes).
                int want = Mathf.Min(nN, Volume.MAXF);
                while (pl.jetPts.Count < want * 4) pl.jetPts.Add(new Pt());
                float mergeX = H * 0.85f;
                for (int k = 0; k < want; k++)
                {
                    Vector3 nz = pl.flames[k].a;
                    float rk = pl.flames[k].r;
                    Vector3 off = Vector3.ProjectOnPlane(nz - emitL, dirL);
                    // end beyond the confluence (thinning out, overlaps with the column), middle, near nozzle, nozzle
                    for (int j = 0; j < 4; j++)
                    {
                        float f = j == 0 ? 1.15f : NX[j - 1];
                        float x = f * mergeX;
                        Vector3 pw = nz + dirL * (x * squeeze) - off * (Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(f)) * 0.65f);
                        float rr = rk * 1.3f + (rHead * 0.7f - rk * 1.3f) * Mathf.Pow(Mathf.Clamp01(x / H), 0.7f);   // widening fast right behind the nozzle, then up to the column head
                        if (j == 0) SetJetPt(pl.jetPts[k * 4], pw, rr, jd * 0.35f, 0.8f, 0.5f);
                        else SetJetPt(pl.jetPts[k * 4 + j], pw, rr, jd * ND[j - 1] * JetThin(NX[j - 1], boostI), NL[j - 1], NJ[j - 1]);
                    }
                }
                pl.nJets = want;
                // the column starts thin at the confluence and fades in over the booster jets
                SetJetPt(pl.vPts[0], emitL + dirL * (mergeX * 0.6f * squeeze), spread + R * 1.5f, jd * 0.3f, 0.6f, 0.5f);
                pl.nVirt = 1;
                pl.virtCut = false;
                float rk0 = pl.flames.Count > 0 ? pl.flames[0].r : R;
                pl.fineA = emitL; pl.fineB = emitL + dirL * (mergeX * 1.15f * squeeze); pl.fineR = spread + rHead * 0.9f; pl.fineStep = Mathf.Clamp(rk0 * 0.3f * Mathf.Sqrt(expand), 0.03f, 0.5f);
            }

            // ----- smoke column (starts on the ground; smoke born there barely swells) -----
            bool column = thick && (ty.columnMaxH < 0f || a.hGround < ty.columnMaxH);
            Vector3 pL = emitL + dirL * (H * squeeze);
            float gMul = hitGround ? 0.15f + 0.85f * Mathf.Clamp01((gNoz - H * 0.5f) / (H * 2.5f)) : 1f;
            // smoke born on the ground lies flat and wide (as if pushed aside by the jet) instead of wrapping the boosters
            // as a round cloud; it becomes round with altitude
            float gk = Mathf.InverseLerp(0.15f, 1f, gMul);
            float gSq = Mathf.Lerp(0.35f, 1f, gk);
            // slow rocket (liftoff): much smoke per metre -> thick column (cross-section ~ output / speed). The head still
            // starts as wide as the jet end and then swells (no step at the handover)
            // (not the smoke right at the pad: it only swells once the rocket is far enough above it - SimPoints)
            float kSlow = pl.vValid ? Mathf.Lerp(1f, Mathf.Clamp(Mathf.Pow(45f / Mathf.Max(pl.vRocket, 1f), 0.35f), 1f, 1.6f), gk) : 1f;
            float gR0 = r0 * Mathf.Lerp(0.75f, 1f, gk) * kSlow;
            float rSt = rStartCol / kSlow;
            float gNear = 1f - gk;
            // column foot: shortly after liftoff the column becomes really wide at the bottom (fills the middle between the banks of
            // the ground cloud) and tapers to the normal width higher up. Target ~ columnFoot x size of the ground cloud; it only
            // swells once the rocket is far enough above it (SimPoints) - the rocket stays visible
            GroundCloud gcF = (pl.groundVol != null && !pl.groundVol.dead) ? pl.groundVol.cloud : null;
            float foot = 0f, rFootT = 0f, wideT = 1f;
            if (gcF != null && Cfg.columnFoot > 0f)
            {
                float hB = hitGround ? Mathf.Max(0f, gNoz - H * squeeze) : Mathf.Max(0f, a.hGround - H);
                float Rmf = Mathf.Max(gcF.Rmax, 10f);
                foot = 1f - Mathf.SmoothStep(0f, 1f, hB / (2.5f * Rmf));
                float rNorm = gR0 * (1f + 2f * ty.growth);                 // normal final size of this point
                rFootT = Mathf.Lerp(rNorm, Cfg.columnFoot * Rmf, foot);
                wideT = Mathf.Max(1f, rFootT / Mathf.Max(rNorm, 0.5f));
            }
            pl.dbg ="rho=" + rho.ToString("F3") + " h=" + a.hGround.ToString("F0") + " thr=" + thr.ToString("F2") + " d=" + dMax.ToString("F2") + " spread=" + spread.ToString("F2") + " noz=" + nN + " ground=" + (hitGround ? gNoz.ToString("F1") : "-") + " r0=" + r0.ToString("F1") + " flame=" + Lf.ToString("F1") + " jet=" + H.ToString("F1");
            if (column)
            {
                Volume vol = pl.column;
                if (vol == null || !vol.open || vol.dead) vol = NextSection(pl, vol, ty, ColumnPt(pL, gR0, dens, gSq, gMul, gNear, rSt, foot, wideT, rFootT, ty));
                else
                {
                    // last point = head at the jet end (carried along); far enough from the one before -> it stays in place
                    Pt head = vol.pts[vol.pts.Count - 1];
                    Pt prev = vol.pts.Count >= 2 ? vol.pts[vol.pts.Count - 2] : null;
                    float spacing = Mathf.Max(r0 * Cfg.columnSpacing, 6f);
                    float dist = (pL - (prev != null ? prev.pos : head.pos)).magnitude;
                    if ((pL - head.pos).magnitude > 5000f) { vol.open = false; pl.column = null; }
                    else if ((prev == null || dist >= spacing) && vol.pts.Count < Volume.COLMAX) vol.pts.Add(ColumnPt(pL, gR0, dens, gSq, gMul, gNear, rSt, foot, wideT, rFootT, ty));
                    else
                    {
                        head.pos = pL; head.age = 0f; head.vel = Vector3.zero; head.r0 = gR0; head.dens0 = dens; head.rStart = rSt;
                        head.gMul = gMul; head.gMul0 = gMul; head.squash = gSq; head.sq0 = gSq; head.gNear = gNear;
                        head.foot = foot; head.wideT = wideT; head.rFootT = rFootT; head.wide = 1f;
                        // section full and the head a whole spacing on: the section ends with the head, the next one begins.
                        // Both share the whole last segment (crossfade over its length) - it used to be split one frame after
                        // the last point, so the shared segment was one frame of motion long: a hard cut right behind the jet,
                        // where the glow of the new section ended abruptly
                        if (prev != null && dist >= spacing) vol = NextSection(pl, vol, ty, ColumnPt(pL, gR0, dens, gSq, gMul, gNear, rSt, foot, wideT, rFootT, ty));
                    }
                }
            }
            else if (pl.column != null) { pl.column.open = false; pl.column = null; }
            pl.jetActive = pl.column != null && pl.column.open && pl.column.pts.Count > 0;

            // own near-field volume while no column carries the jet (thin air, vacuum)
            if (!pl.jetActive)
            {
                if (pl.jet == null || pl.jet.go == null || pl.jet.dead) { pl.jet = NewVolume(ty); if (pl.jet != null) { pl.jet.jet = true; pl.jet.owner = pl; } }
                if (pl.jet != null)
                {
                    int want = 1 + pl.nVirt;
                    while (pl.jet.pts.Count < want) pl.jet.pts.Add(new Pt());
                    while (pl.jet.pts.Count > want) pl.jet.pts.RemoveAt(pl.jet.pts.Count - 1);
                    SetJetPt(pl.jet.pts[0], pL, rHead, jd * 0.35f, 0.9f, 0.5f);   // without a column the jet thins out
                    for (int j = 0; j < pl.nVirt; j++) { Pt s = pl.vPts[j]; SetJetPt(pl.jet.pts[j + 1], s.pos, s.r0, s.dens0, s.lumpW, s.jetW); }
                }
            }
            else if (pl.jet != null) { pl.jet.open = false; pl.jet.pts.Clear(); pl.jet = null; }

            // give flames, jet pattern, booster jets and fine steps to the volume that draws the near field
            Volume host = pl.jetActive ? pl.column : pl.jet;
            if (host != null)
            {
                host.host = true;
                host.jetOriginL = emitL;
                host.flames.AddRange(pl.flames);
                host.fineA = pl.fineA; host.fineB = pl.fineB; host.fineR = pl.fineR; host.fineStep = pl.fineStep;
            }

            // ----- ground cloud: large billows in the lowest column section (same pass as column foot and jets) -----
            GroundCloud gc = (pl.groundVol != null && !pl.groundVol.dead) ? pl.groundVol.cloud : null;
            if (Cfg.groundCloud && hitGround && rho > 0.02f && pl.column != null)
            {
                Vector3 hitL = bt.InverseTransformPoint(hitW);
                float S = thr * Mathf.Clamp01(1.25f - hitDist / gRange) * Mathf.Clamp01(ty.ground / 2.2f) * ty.strength;
                if (gc != null && (gc.dead || (gc.centerL - hitL).magnitude > gc.Rmax * 1.5f + 10f)) { gc.feeding = false; gc = null; }
                if (gc == null && pl.column.cloud == null)
                {
                    List<Vector3> exitsL = new List<Vector3>();
                    foreach (Vector3 ew in a.trenchW) exitsL.Add(bt.InverseTransformPoint(ew));
                    gc = CreateCloud(hitL, exitsL);
                    pl.column.cloud = gc;
                    pl.groundVol = pl.column;
                }
                if (gc != null)
                {
                    gc.feeding = true;
                    gc.feedS = S;
                    gc.gNoz = gNoz;
                    gc.hitNowL = hitL;
                    gc.Rmax = Mathf.Max(gc.Rmax, Mathf.Max((14f * dEff * Mathf.Sqrt(Mathf.Max(thr, 0.1f)) + 28f * Mathf.Sqrt(tTot / 1000f)) * Cfg.groundSize, gc.exitDist * 0.85f));   // at least as far as the trench exits
                    gc.rJet = Mathf.Max(gc.rJet, dEff * 1.2f + spread);
                    gc.densBase = densF;
                    // firelight at the impact: the cloud glows from inside there
                    // (inserted first: with several boosters the flames fill the other slots)
                    if (Cfg.glow > 0f) glows.Insert(0, new Glow { pos = hitL + gc.upL * (gc.rJet * 0.4f), posB = hitL + gc.upL * (gc.rJet * 0.9f), strength = Cfg.glow * (1.2f + 2f * boostI) * S * pl.flick, radius = gc.rJet * (3.2f + 4f * boostI) });
                }
            }
            else if (gc != null) gc.feeding = false;
        }

        // Create the ground cloud: impact, orientation and the flame trenches (every exit within reach; exits in about the
        // same direction count as one). The smoke parcels are only created while feeding (StepCloud).
        GroundCloud CreateCloud(Vector3 hitL, List<Vector3> exitsL)
        {
            GroundCloud g = new GroundCloud();
            g.centerL = hitL;
            g.hitNowL = hitL;
            g.upL = hitL.normalized;
            g.e1L = Vector3.Cross(g.upL, Mathf.Abs(g.upL.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            g.e2L = Vector3.Cross(g.upL, g.e1L);
            g.life = Cfg.trailLife * 0.3f * UnityEngine.Random.Range(0.9f, 1.1f);
            g.noiseK = new Vector3(UnityEngine.Random.value, UnityEngine.Random.value, UnityEngine.Random.value) * 50f;
            g.reachF = UnityEngine.Random.Range(0.85f, 1.2f);
            g.heightF = UnityEngine.Random.Range(0.85f, 1.25f);
            g.widthF = UnityEngine.Random.Range(0.85f, 1.2f);
            if (exitsL != null && exitsL.Count > 0)
            {
                // KSP marks a wide trench exit with several emitters (KSC level 2: two each north and south): emitters
                // within ~45 deg of each other are one exit, in their middle
                List<Vector3> pts = new List<Vector3>();
                List<int> cnt = new List<int>();
                foreach (Vector3 e in exitsL)
                {
                    Vector3 h = Vector3.ProjectOnPlane(e - hitL, g.upL);
                    if (h.magnitude <= 3f || h.magnitude >= 250f) continue;
                    int same = -1;
                    for (int i = 0; i < pts.Count; i++)
                        if (Vector3.Dot(Vector3.ProjectOnPlane(pts[i] / cnt[i] - hitL, g.upL).normalized, h.normalized) > 0.7f) same = i;
                    if (same < 0) { pts.Add(e); cnt.Add(1); }
                    else { pts[same] += e; cnt[same]++; }
                }
                List<Vector3> dirs = new List<Vector3>();
                for (int i = 0; i < pts.Count; i++) { pts[i] /= cnt[i]; dirs.Add(Vector3.ProjectOnPlane(pts[i] - hitL, g.upL)); }
                while (dirs.Count > GroundCloud.MaxExits)   // (no pad has that many: keep the farthest)
                {
                    int near = 0;
                    for (int i = 1; i < dirs.Count; i++) if (dirs[i].magnitude < dirs[near].magnitude) near = i;
                    dirs.RemoveAt(near); pts.RemoveAt(near);
                }
                g.nExit = dirs.Count;
                for (int i = 0; i < g.nExit; i++)
                {
                    // emission direction per side slightly turned (+-7 deg): the clouds are not mirror images
                    g.exitL[i] = pts[i];
                    g.exitDir[i] = RotH(g, dirs[i].normalized, UnityEngine.Random.Range(-0.12f, 0.12f));
                    g.exitDist = Mathf.Max(g.exitDist, dirs[i].magnitude);
                }
            }
            // one trench side dominates (as in real launches: the big cloud on one side): amount 1.25-1.6 : 1 against
            // each other side (the reach only a little - all sides stay long banks), plus higher towers; the others lower
            int dom = UnityEngine.Random.Range(0, Mathf.Max(g.nExit, 1));
            float q = Mathf.Sqrt(UnityEngine.Random.Range(1.25f, 1.6f));
            for (int i = 0; i < GroundCloud.MaxExits; i++)
            {
                g.exitF[i] = (i == dom ? q : 1f / q) * UnityEngine.Random.Range(0.96f, 1.04f);
                g.sideH[i] = i == dom ? UnityEngine.Random.Range(1.0f, 1.1f) : UnityEngine.Random.Range(0.82f, 0.95f);
                g.emitAcc[i] = 0.999f;   // the first burst comes at once
            }
            // terrain around the impact into the log (heights above the impact point, along and across the trench)
            if (Cfg.debugLog && groundHit != null && bodyT != null)
            {
                Vector3 a1 = g.nExit > 0 ? g.exitDir[0] : g.e1L;
                Vector3 a2 = Vector3.Cross(g.upL, a1);
                string s = "Ground cloud created: trenches ";
                if (g.nExit == 0) s += "none";
                for (int e = 0; e < g.nExit; e++)
                    s += (e > 0 ? ", " : "") + "d=" + Vector3.ProjectOnPlane(g.exitL[e] - hitL, g.upL).magnitude.ToString("F0") + " m h=" + Vector3.Dot(g.exitL[e] - hitL, g.upL).ToString("F1") + " m F=" + g.exitF[e].ToString("F2");
                s += " | ground above impact along:";
                for (int k = -8; k <= 8; k++) s += " " + (k * 10) + ":" + ProbeGround(g, hitL + a1 * (k * 10f)).ToString("F1");
                s += " | across:";
                for (int k = -8; k <= 8; k++) s += " " + (k * 10) + ":" + ProbeGround(g, hitL + a2 * (k * 10f)).ToString("F1");
                Cfg.Log(s);
            }
            return g;
        }

        // main-thread time per frame (log): simulation, assembling the volumes, uniforms, bake dispatches, command buffer
        static readonly double TickMs = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        long pSim, pBuild, pCommon, pBake, pCull, pRebuilt;
        int pFrames;
        static long Now() { return System.Diagnostics.Stopwatch.GetTimestamp(); }

        public string ProfileState()
        {
            if (pFrames == 0) return "";
            double f = TickMs / pFrames;
            string r = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "cpu/frame: sim {0:0.00} ms, build {1:0.00} ms, uniforms {2:0.00} ms, bake {3:0.00} ms, draw {4:0.00} ms ({5:0.0} rebuilt)",
                pSim * f, pBuild * f, pCommon * f, pBake * f, pCull * f, (double)pRebuilt / pFrames);
            pSim = pBuild = pCommon = pBake = pCull = pRebuilt = 0;
            pFrames = 0;
            return r;
        }

        public string DebugState()
        {
            int vis = 0, pts = 0;
            foreach (Volume v in volumes) { if (v.visible) vis++; pts += v.pts.Count; }
            string s = "volumes=" + volumes.Count + " visible=" + vis + " points=" + pts + " rebuilt=" + statUpdated
                + " forced=" + statForced[0] + "/" + statForced[1] + "/" + statForced[2] + "/" + statForced[3] + "/" + statForced[4]
                + " grids=" + statRealloc + " (" + statPoolHit + " reused, " + (pRealloc * TickMs).ToString("F1") + " ms)";
            for (int i = 0; i < statForced.Length; i++) statForced[i] = 0;
            statRealloc = statPoolHit = statPoolNew = 0; pRealloc = 0;
            foreach (KeyValuePair<string, Plume> kv in plumes)
            {
                GroundCloud g = kv.Value.groundVol != null ? kv.Value.groundVol.cloud : null;
                s += " | " + kv.Key + ": " + kv.Value.dbg + " col=" + (kv.Value.column != null ? kv.Value.column.pts.Count.ToString() : "-") + " gnd=" + (g != null ? g.R.ToString("F0") + "m" : "-") + " jets=" + kv.Value.nJets;
            }
            return s;
        }

        // Close plumes that were not emitted in this frame any more. A short gap (an engine without thrust for a frame or
        // two, e.g. while the launch clamps let go, or another mod resetting the engine) does not end the plume: it is held
        // as it was. Ending it would start a new plume with a new column and ground cloud on top of the old ones.
        public static int HoldFrames = 30;   // preview PFX_NOHOLD=1: 0 (the old behaviour, for comparison)
        const float HoldSeconds = 0.25f;
        readonly List<Plume> held = new List<Plume>();

        public void EndEmit()
        {
            List<string> gone = null;
            held.Clear();
            foreach (KeyValuePair<string, Plume> kv in plumes)
                if (!kv.Value.touched)
                {
                    Plume pl = kv.Value;
                    pl.idleFrames++;
                    if (pl.lastIn != null && pl.lastBt != null && pl.idleFrames <= HoldFrames && Time.unscaledTime - pl.lastEmitT < HoldSeconds)
                    {
                        held.Add(pl);
                        continue;
                    }
                    pl.jetActive = false;
                    pl.flames.Clear();
                    pl.nJets = 0;
                    if (pl.column != null) pl.column.open = false;
                    if (pl.jet != null) { pl.jet.open = false; pl.jet.pts.Clear(); }
                    if (pl.groundVol != null && pl.groundVol.cloud != null) pl.groundVol.cloud.feeding = false;
                    if (gone == null) gone = new List<string>();
                    gone.Add(kv.Key);
                    if (pl.holdN > 0) LogHolds(kv.Key, pl);
                    Cfg.Log("Plume " + kv.Key + " ended");
                }
            if (gone != null) foreach (string k in gone) plumes.Remove(k);
            foreach (Plume pl in held) EmitPlume(pl, HeldInput(pl), pl.lastBt, 0f);   // as in a frame without a physics step
        }

        // the last input, carried along with the rocket since then (world positions rebuilt from the body-local ones)
        PlumeInput HeldInput(Plume pl)
        {
            PlumeInput a = pl.lastIn, h = new PlumeInput();
            Transform bt = pl.lastBt;
            Vector3 mv = pl.vValid ? pl.vRocketL * Mathf.Clamp((float)(NowUT() - pl.lastGameT), 0f, 0.6f) : Vector3.zero;
            h.type = a.type; h.dir = bt.TransformDirection(pl.lastDirInL); h.thr = a.thr; h.dEff = a.dEff; h.dMax = a.dMax; h.spread = a.spread;
            h.tTot = a.tTot; h.rho = a.rho; h.hGround = a.hGround;
            h.emitW = bt.TransformPoint(pl.lastEmitInL + mv);
            foreach (Vector3 n in pl.lastNozL) h.nozW.Add(bt.TransformPoint(n + mv));
            h.nozD.AddRange(a.nozD);
            foreach (Vector3 n in pl.lastTrenchL) h.trenchW.Add(bt.TransformPoint(n));
            return h;
        }

        void LogHolds(string key, Plume pl)
        {
            Cfg.Log("Plume " + key + " held over " + pl.holdN + " gap(s) without thrust (longest " + pl.holdMax + " frame(s))" + (pl.holdLogT > 0f ? " since " + (Time.unscaledTime - pl.holdLogT).ToString("F0") + " s" : ""));
            pl.holdLogT = Time.unscaledTime; pl.holdN = 0; pl.holdMax = 0;
        }

        // ---------- motion ----------
        // Simulated, rebuilt and baked every frame: the open head and the section right behind it, the jet, the ground cloud
        // while it grows and the youngest sections near the camera (they change fast and must stay in step with their
        // neighbours: rebuilt only every second frame, the overlap of two sections showed a seam in the column). The others
        // collect the time and catch up when rebuilt (Render: when the change would show - near the camera that keeps
        // neighbours within a fraction of a pixel; it used to be every frame for all sections younger than 8 s within 3 km,
        // ~95 a frame with five burning boosters).
        static bool IsActive(Volume v)
        {
            if (v.open || v.jet) return true;
            if (v.cloud != null && (v.cloud.feeding || v.cloud.age < 90f)) return true;
            if (v.nextSec != null && v.nextSec.open) return true;   // right behind the head: shares its segment with it
            return v.newestAge < 1f && v.camDist < 3000f;
        }

        public void Simulate(float dtUT, float dt, Vector3 windL)
        {
            lastWind = windL;
            if (dt > 0f) foreach (Plume pl in plumes.Values) if (pl.noiseInit) pl.anchorL += windL * (Cfg.windDrift * dt);
            long t0 = Now();
            for (int vi = 0; vi < volumes.Count; vi++)
            {
                Volume v = volumes[vi];
                if (v.dead) continue;
                v.accUT += dtUT;
                v.accDt += dt;
                v.sinceUT += dtUT;
                v.sinceDt += dt;
                if (IsActive(v)) SimVolume(v);
            }
            RemoveDead();
            pSim += Now() - t0;
        }

        void SimVolume(Volume v)
        {
            float dtUT = v.accUT, dt = v.accDt;
            v.accUT = 0f; v.accDt = 0f;
            if (v.jet) { if (v.pts.Count == 0 && !v.open) v.dead = true; return; }
            // catch up on a long accumulated time in sub-steps (motion stays stable)
            int nsub = dt > 0.5f ? Mathf.Min(Mathf.CeilToInt(dt / 0.5f), 120) : 1;
            for (int s = 0; s < nsub; s++)
            {
                SimPoints(v, dtUT / nsub, dt / nsub);
                if (v.cloud != null) { StepCloud(v.cloud, dtUT / nsub, dt / nsub); if (v.cloud.dead) v.cloud = null; }
            }
            if (v.pts.Count == 0 && v.cloud == null && !v.open) { v.dead = true; return; }
            if (!v.open && v.owner != null)
            {
                Decimate(v);
                TryMerge(v);
            }
        }

        void SimPoints(Volume v, float dtUT, float dt)
        {
            Vector3 wv = Vector3.zero;
            if (dt > 0f && v.pts.Count > 0)
            {
                // the noise reference drifts with the wind at the altitude of this section (the pattern sticks to the smoke); the column
                // foot drifts more strongly, like the ground cloud
                Pt mid = v.pts[v.pts.Count / 2];
                wv = ShearWind(lastWind, mid.pos.normalized, mid.pos.magnitude - mid.rMin) * Mathf.Lerp(Cfg.windDrift, Cfg.groundDrift, mid.foot);
                if (v.anchored && !v.jet) v.anchorL += wv * dt;
            }
            for (int i = v.pts.Count - 1; i >= 0; i--)
            {
                Pt p = v.pts[i];
                p.age += dtUT;
                if (p.age >= p.life) { v.pts.RemoveAt(i); continue; }
                if (dt <= 0f) continue;
                // smoke born on the ground: flat and slowed while the rocket is low (it stays visible); once the rocket is
                // far enough above (or the plume has ended), it swells and becomes round - the column foot gets thick like the Shuttle's
                if (p.gNear > 0f)
                {
                    Plume ow = v.owner;
                    float rel = 1f;
                    if (ow != null && ow.touched && ow.jetH > 0f) rel = Mathf.SmoothStep(0f, 1f, ((ow.emitL - p.pos).magnitude - 1.5f * ow.jetH) / (3f * ow.jetH));
                    float gT = Mathf.Lerp(p.gMul0, Mathf.Max(p.gMul0, 1f + 0.2f * p.gNear), rel);
                    if (gT > p.gMul) p.gMul = Mathf.MoveTowards(p.gMul, gT, 0.7f * dt);
                    float sT = Mathf.Lerp(p.sq0, Mathf.Max(p.sq0, 0.85f), rel);
                    if (sT > p.squash) p.squash = Mathf.MoveTowards(p.squash, sT, 0.45f * dt);
                }
                // column foot: swells really wide as soon as the rocket is more than its target size above it (the rocket stays
                // visible), and fills the middle between the banks of the ground cloud
                if (p.wideT > 1.001f && p.wide < p.wideT)
                {
                    Plume ow = v.owner;
                    float rel = 1f;
                    if (ow != null && ow.touched && ow.jetH > 0f)
                        rel = Mathf.SmoothStep(0f, 1f, ((ow.emitL - p.pos).magnitude - (ow.jetH + 1.2f * p.rFootT)) / (ow.jetH + p.rFootT));
                    float wT = Mathf.Lerp(1f, p.wideT, rel);
                    if (wT > p.wide) p.wide = Mathf.MoveTowards(p.wide, wT, 0.45f * dt);
                }
                Vector3 up = p.pos.normalized;
                Vector3 w = ShearWind(lastWind, up, p.pos.magnitude - p.rMin) * Mathf.Lerp(Cfg.windDrift, Cfg.groundDrift, p.foot);
                p.vel += (w - p.vel) * Mathf.Clamp01(p.drag * dt);   // smoke drifts only weakly with the wind
                p.vel += up * (p.rise * Mathf.Exp(-p.age / 40f) * dt);
                p.pos += p.vel * dt;
                float r = Radius(p, v.growth);
                float minR = p.rMin + r * p.squash * 0.6f;
                float rr = p.pos.magnitude;
                if (rr < minR) { p.pos = p.pos / rr * minR; float vr = Vector3.Dot(p.vel, up); if (vr < 0f) p.vel -= up * vr; }
            }
            v.newestAge = v.pts.Count > 0 ? v.pts[v.pts.Count - 1].age : 1e9f;
        }

        // old sections: the billows are much larger than their spacing -> drop every second inner point
        // (the first and last two stay: they belong to the crossfade with the neighbouring sections)
        static void Decimate(Volume v)
        {
            int n = v.pts.Count;
            if (n <= 6 || v.newestAge < 60f) return;
            int m = n / 2;
            float sp = (v.pts[m].pos - v.pts[m - 1].pos).magnitude;
            if (Radius(v.pts[m], v.growth) < 2f * sp) return;
            for (int i = n - 3; i >= 2; i -= 2) v.pts.RemoveAt(i);
        }

        // merge two old, thinned-out neighbouring sections into one (fewer volumes, less overlap)
        void TryMerge(Volume v)
        {
            Volume nx = v.nextSec;
            if (nx == null || nx.dead || nx.open || !v.fadeEnd || !nx.fadeStart || nx.cloud != null) return;
            if (v.newestAge < 60f) return;
            if (v.pts.Count < 2 || nx.pts.Count < 2 || v.pts.Count + nx.pts.Count - 2 > Volume.MERGEMAX) return;
            // bring the neighbours up to date
            if (nx.accDt > 0f || nx.accUT > 0f)
            {
                int ns = nx.accDt > 0.5f ? Mathf.Min(Mathf.CeilToInt(nx.accDt / 0.5f), 120) : 1;
                for (int s = 0; s < ns; s++) SimPoints(nx, nx.accUT / ns, nx.accDt / ns);
                nx.accUT = 0f; nx.accDt = 0f;
            }
            if (nx.pts.Count < 2 || v.pts.Count + nx.pts.Count - 2 > Volume.MERGEMAX) return;
            v.pts.RemoveRange(v.pts.Count - 2, 2);
            v.pts.AddRange(nx.pts);
            v.fadeEnd = nx.fadeEnd;
            v.nextSec = nx.nextSec;
            if (v.nextSec != null) v.nextSec.prevSec = v;
            nx.prevSec = null; nx.nextSec = null;
            nx.pts.Clear();
            nx.dead = true;
            v.newestAge = v.pts[v.pts.Count - 1].age;
            v.lastUpd = int.MinValue / 2;   // redraw at once
        }

        const int MAXPARCELS = 104;       // smoke parcels per ground cloud in total (fast stream + calm ones + merging ones)
        const int MAXCALM = 40;           // calm parcels: above this the most redundant ones merge
        const float SQFAST = 0.36f;       // fast stream: flat layer along the ground (wall jet), only the head gets tall

        // rotate the horizontal direction about the vertical
        static Vector3 RotH(GroundCloud g, Vector3 d, float a)
        {
            return d * Mathf.Cos(a) + Vector3.Cross(g.upL, d) * Mathf.Sin(a);
        }

        void AddParcel(GroundCloud g, int stream, Vector3 pos, Vector3 vel, float r)
        {
            if (g.lobes.Count >= MAXPARCELS) { g.stRefused++; return; }   // (practically never happens: the calm ones are limited all the time)
            g.lobes.Add(new Lobe { stream = stream, seq = g.seqNext++, pos = pos, origin = pos, vel = vel, v0 = Mathf.Max(vel.magnitude, 1f), r = r, squash = SQFAST,
                capF = UnityEngine.Random.Range(0.75f, 1.25f), sqF = UnityEngine.Random.Range(0.85f, 1.15f), growF = UnityEngine.Random.Range(0.8f, 1.2f) });
        }

        // Make room: the most hidden calm parcel (the one sitting deepest, relative to its size, inside a neighbour of about
        // the same size or larger) merges into it - it shrinks in place, the neighbour grows by its volume. So redundant
        // parcels in the crowd at the head disappear first, not the small, flat ones at the pad
        // (the low part of the wedge)
        static bool MergeRedundant(GroundCloud g)
        {
            Lobe sm = null, best = null;
            float bq = -1e9f;
            int n = g.lobes.Count;
            for (int i = 0; i < n; i++)
            {
                Lobe A = g.lobes[i];
                if (A.dead || A.into != null || A.Streaming) continue;
                for (int j = 0; j < n; j++)
                {
                    if (j == i) continue;
                    Lobe B = g.lobes[j];
                    if (B.dead || B.into != null || B.Streaming || B.r < A.r * 0.7f) continue;
                    float q = (A.r + B.r - (B.pos - A.pos).magnitude) / Mathf.Max(A.r, 0.1f);
                    if (q > bq) { bq = q; sm = A; best = B; }
                }
            }
            if (sm == null) return false;
            sm.into = best;
            return true;
        }

        // distance in the shape of a parcel with this squash (its vertical axis scaled: 1 = its horizontal radius)
        static float NormDist(GroundCloud g, Vector3 d, float sq)
        {
            float z = Vector3.Dot(d, g.upL);
            Vector3 h = d - g.upL * z;
            z /= Mathf.Max(sq, 0.05f);
            return Mathf.Sqrt(h.sqrMagnitude + z * z);
        }

        // how far parcel L sticks out of T (m, in T's horizontal scale; <= 0 = inside), conservatively
        static float Protrusion(GroundCloud g, Lobe L, Lobe T)
        {
            return NormDist(g, L.pos - T.pos, T.squash) + L.r * Mathf.Max(1f, L.squash / Mathf.Max(T.squash, 0.05f)) - T.r;
        }

        // horizontal distance from the cloud centre relative to the reach (0 = pad, ~1 = front)
        static float XN(GroundCloud g, Vector3 pos, float Rm)
        {
            return Vector3.ProjectOnPlane(pos - g.centerL, g.upL).magnitude / (0.9f * Rm);
        }

        // Final size of a parcel: wedge - small, flat parcels at the pad, large towers further out. Plus the wedge line:
        // the cloud may only be low at the pad and rises outward (height 8 m + 0.6 x distance, top of a
        // parcel ~1.55 r sq) - otherwise the big billows reach up to the rocket (two round balls, a "dumbbell")
        // With flame trenches only the trench streams build the high towers (long banks on both sides, as in real
        // launches); the smoke flowing over the pad from the impact all around stays a lower collar - otherwise, depending on
        // the view direction, a tall tower stands between viewer and rocket. Without trenches it is the whole cloud (ring).
        static bool Apron(GroundCloud g, Lobe L) { return g.nExit > 0 && L.stream >= GroundCloud.MaxExits; }

        float CapAt(GroundCloud g, Lobe L, float rCap, float Rm)
        {
            float hz = Vector3.ProjectOnPlane(L.pos - g.centerL, g.upL).magnitude;
            float xN = hz / (0.9f * Rm);
            float hS = L.stream < GroundCloud.MaxExits ? g.sideH[L.stream] : 1f;
            bool apron = Apron(g, L);
            // the cloud keeps growing for a long time (~60 % larger after one and a half minutes): it drifts and spreads
            float ageF = 1f + 0.6f * Mathf.SmoothStep(0f, 1f, (L.age - 8f) / 90f);
            float cap = rCap * L.capF * Mathf.Lerp(0.42f, 1.15f, Mathf.SmoothStep(0f, 1f, (xN - 0.2f) / 0.9f)) * (apron ? 0.8f : 1f) * ageF;
            float wedge = (8f + (apron ? 0.35f : 0.6f) * hz) * g.heightF * hS * ageF / (1.55f * Mathf.Max(SqRest(g, L, xN), 0.5f));
            return Mathf.Min(cap, wedge);
        }

        // shape of a calm parcel: flat at the pad, a tower further out (taller than wide); the collar stays flatter
        static float SqRest(GroundCloud g, Lobe L, float xN)
        {
            float hS = L.stream < GroundCloud.MaxExits ? g.sideH[L.stream] : 1f;
            float w = Mathf.SmoothStep(0f, 1f, (xN - 0.25f) / 0.85f);
            if (Apron(g, L)) return Mathf.Min(Mathf.Lerp(0.5f, 0.85f * g.heightF, w) * L.sqF, 0.95f);
            return Mathf.Min(Mathf.Lerp(0.5f, 1.25f * g.heightF * hS, w) * L.sqF, 1.4f);
        }

        // ground height under a parcel (above the impact plane): median of 5 samples - holes like the flame shaft and
        // single buildings do not count. upper: second-highest sample
        float[] h5 = new float[5];
        float GroundUnder(GroundCloud g, Lobe L, Vector3 hp, float r, float speed, bool upper)
        {
            if (groundHit == null || bodyT == null) return L.gInit ? L.gH : 0f;
            float dd = Mathf.Min(r * 0.4f, 10f) + 4f;
            float mv = Mathf.Max(Mathf.Max(2.5f, 0.08f * r), 0.06f * speed);
            if (L.gInit && (hp - L.gQ).sqrMagnitude < mv * mv && Mathf.Abs(dd - L.gD) < 0.25f * dd) return L.gH;
            h5[0] = ProbeGround(g, hp);
            h5[1] = ProbeGround(g, hp + g.e1L * dd);
            h5[2] = ProbeGround(g, hp - g.e1L * dd);
            h5[3] = ProbeGround(g, hp + g.e2L * dd);
            h5[4] = ProbeGround(g, hp - g.e2L * dd);
            Array.Sort(h5);
            L.gH = upper ? h5[3] : h5[2];
            L.gQ = hp; L.gD = dd; L.gInit = true;
            return L.gH;
        }

        // vertically from above onto the ground (terrain, pad; vessels do not count): height above the impact plane
        float ProbeGround(GroundCloud g, Vector3 pL)
        {
            Vector3 hitW; float dist;
            if (groundHit(bodyT.TransformPoint(pL + g.upL * 90f), bodyT.TransformDirection(-g.upL), 180f, out hitW, out dist))
                return Mathf.Clamp(90f - dist, -40f, 40f);
            return 0f;
        }

        // Ground cloud (reference: Shuttle launch STS-129): smoke parcels shoot out with the pressure of the jet - while the rocket
        // stands on the ground mostly out of the flame trenches (right under it stays clear), as it climbs more and more from the
        // impact over the pad and slower (then smoke stays in the middle too). They brake, swell (entrained air),
        // rise (warm) and pile up at the head: there they merge and tower up. Afterwards the cloud keeps
        // spreading for a while.
        void StepCloud(GroundCloud g, float dtUT, float dt)
        {
            g.age += dtUT;
            if (g.feeding) g.tLeave = 0f; else g.tLeave += dtUT;
            float S = g.feeding ? g.feedS : 0f;
            g.M += S * dtUT;
            if (g.age > g.life && !g.feeding) { g.dead = true; return; }
            Vector3 up = g.upL;
            float Rm = Mathf.Max(g.Rmax, 10f);
            float diss = 1f - Mathf.SmoothStep(0f, 1f, (g.age / g.life - 0.55f) / 0.45f);
            float b = g.densBase * diss * 1.3f;                                                  // dense like real launch clouds
            float ft = g.nExit > 0 ? 1f - Mathf.SmoothStep(0f, 1f, (g.gNoz - 20f) / 50f) : 0f;   // share through the trenches (up to ~70 m altitude)
            float press = Mathf.Clamp01(1.3f - g.gNoz / 60f);                                    // pressure on the ground
            float r0 = g.rJet * 1.1f + 2.5f;                                                     // thick parcels: much smoke, a wide stream
            float burst = 1f + 1.2f * Mathf.Exp(-g.age / 0.7f);                                  // first burst: dense stream

            // ----- new parcels -----
            if (dtUT > 0f && S > 0.01f)
            {
                // 16 parcels/s through the trenches in total, split by the strength of the exits
                float sumF = 0f;
                for (int e = 0; e < g.nExit; e++) sumF += g.exitF[e];
                for (int e = 0; e < g.nExit; e++)
                {
                    g.emitAcc[e] += dtUT * 16f * burst * S * ft * g.exitF[e] / sumF;
                    while (g.emitAcc[e] >= 1f)
                    {
                        g.emitAcc[e] -= 1f;
                        // different momentum: the parcels come to rest along the whole path (connected from the
                        // exit to the head), the fastest form the head. First the front shoots out (flat and
                        // fast along the ground), then the path fills up
                        Vector3 d = RotH(g, g.exitDir[e], UnityEngine.Random.Range(-0.6f, 0.6f) * g.widthF);
                        float u = UnityEngine.Random.value;
                        if (g.age < 0.5f) u = Mathf.Lerp(0.55f, 1f, u);
                        float v0 = Rm * (0.3f + 1.9f * u) * (0.55f + 0.45f * S) * g.reachF * Mathf.Pow(g.exitF[e], 0.3f);   // reach: both sides a long bank
                        AddParcel(g, e, g.exitL[e] + up * (r0 * 0.2f), d * v0, r0 * 0.85f);
                    }
                }
                // from the impact all around: directions evenly spread (golden angle), reaches scattered - one
                // connected blanket instead of single clouds; without trenches this is the whole ground cloud.
                // With trenches the smoke over the pad only flows out to the open sides, around the trench exits:
                // where the pad has no trench (KSC level 2: west, the ramp; level 3: east and west) no smoke goes
                int ra = GroundCloud.MaxExits;
                g.emitAcc[ra] += dtUT * (g.nExit > 0 ? 9f : 12f) * S * (1f - 0.85f * ft);
                while (g.emitAcc[ra] >= 1f)
                {
                    g.emitAcc[ra] -= 1f;
                    g.radialK++;
                    Vector3 d;
                    if (g.nExit > 0)
                    {
                        float pick = UnityEngine.Random.value * sumF;
                        int e = 0;
                        while (e < g.nExit - 1 && pick > g.exitF[e]) { pick -= g.exitF[e]; e++; }
                        d = RotH(g, g.exitDir[e], UnityEngine.Random.Range(-0.6f, 0.6f));
                    }
                    else
                    {
                        float ag = g.radialK * 2.39996f + UnityEngine.Random.Range(-0.3f, 0.3f) + g.radialPhase;
                        d = g.e1L * Mathf.Cos(ag) + g.e2L * Mathf.Sin(ag);
                    }
                    float a = Mathf.Atan2(Vector3.Dot(d, g.e2L), Vector3.Dot(d, g.e1L));
                    a -= 6.2832f * Mathf.Floor(a / 6.2832f);
                    float v0 = Rm * (0.15f + 1.2f * UnityEngine.Random.value) * (0.25f + 0.75f * press) * S * g.reachF;
                    AddParcel(g, GroundCloud.MaxExits + (Mathf.FloorToInt(a / 0.7854f) & 7), g.hitNowL + d * (g.rJet * 0.5f) + up * (r0 * 0.2f), d * v0, r0 * 1.0f);
                }
            }

            // ----- motion -----
            // many parcels at once (a long hold on the pad): merging ones are absorbed faster, so that the new ones keep coming
            float crowd = 1f + 3f * Mathf.Clamp01((g.lobes.Count - 0.75f * MAXPARCELS) / (0.25f * MAXPARCELS));
            Vector3 wh = Vector3.ProjectOnPlane(lastWind, up) * Cfg.groundDrift;   // the cloud drifts with the surface wind
            if (dt > 0f) g.centerL += wh * dt;
            float rCap = Mathf.Max(Rm * 0.55f, 8f);   // big billows
            for (int i = 0; i < g.lobes.Count; i++)
            {
                Lobe L = g.lobes[i];
                if (L.dead) continue;
                if (L.into != null)
                {
                    // merges into another parcel: shrinks in place (moves after it slowly at most - no jump
                    // across the pad), the target grows by its volume
                    Lobe T = L.into;
                    int guard = 0;
                    while (T.into != null && guard++ < 64) T = T.into;
                    if (T.dead || T == L) { L.into = null; }
                    else
                    {
                        L.into = T;
                        if (dtUT > 0f)
                        {
                            // it is absorbed: it moves after the target slowly and gives it its volume. The part still sticking out
                            // of the target only recedes calmly (a billow sinks into its neighbour over seconds; it used to shrink
                            // within a second wherever it was - parts of the cloud vanished suddenly); once inside it goes quickly
                            float pOld = Protrusion(g, L, T);
                            Vector3 dv = T.pos - L.pos;
                            float dl = dv.magnitude;
                            if (dl > 0.01f) L.pos += dv / dl * Mathf.Min(dl, 3f * dtUT);
                            float rOld = L.r;
                            float rNew = rOld * Mathf.Exp(-dtUT / 0.8f);
                            if (pOld > 0f)
                            {
                                float vp = Mathf.Max(2f, 0.05f * T.r) * crowd;
                                float k = Mathf.Max(1f, L.squash / Mathf.Max(T.squash, 0.05f));
                                float rKeep = (T.r + pOld - vp * dtUT - NormDist(g, L.pos - T.pos, T.squash)) / k;
                                rNew = Mathf.Max(rNew, Mathf.Min(rOld, rKeep));
                            }
                            L.r = rNew;
                            float add = rOld * rOld * rOld - L.r * L.r * L.r;
                            T.r = Mathf.Min(Mathf.Pow(T.r * T.r * T.r + add, 1f / 3f), Mathf.Max(T.r, CapAt(g, T, rCap, Rm)));
                            L.prot = Protrusion(g, L, T);
                        }
                        // only remove it when tiny (and faded out by then) - otherwise a remainder still sticking out pops away.
                        // density and shape glide to the target (if the target itself merges into another one, it switches - without
                        // a jump); the shape slowly: a tall billow merging into a flat one would otherwise collapse at once
                        if (dtUT > 0f)
                        {
                            float kf = Mathf.Clamp01(dtUT / 0.4f);
                            L.dens += (T.dens * Mathf.SmoothStep(0f, 1f, L.r / Mathf.Max(0.3f * T.r, 0.01f)) - L.dens) * kf;
                            L.squash += (T.squash - L.squash) * Mathf.Clamp01(dtUT / (L.prot > 0f ? 4f : 0.6f));
                        }
                        if (L.r < 0.08f * T.r || L.r < 0.8f) L.dead = true;
                        continue;
                    }
                }
                if (dtUT <= 0f) continue;
                L.age += dtUT;
                Vector3 vh = Vector3.ProjectOnPlane(L.vel, up);
                float vz = Vector3.Dot(L.vel, up);
                float sp = vh.magnitude;
                vh *= Mathf.Exp(-dtUT / (L.stream < GroundCloud.MaxExits ? 0.8f : 1.0f));
                // after braking the cloud keeps spreading for a while: fanning out from the emission point (also sideways)
                Vector3 ow = Vector3.ProjectOnPlane(L.pos - L.origin, up);
                float ol = ow.magnitude;
                if (ol > 0.5f)
                {
                    ow /= ol;
                    // even widening (slow inside, faster outside): the middle does not empty. Decays slowly
                    // (the cloud does not stop quickly, it keeps spreading for a long time)
                    float vs = 2.4f * Mathf.Exp(-L.age / 40f) * (0.4f + Rm / 60f) * Mathf.Clamp(ol / (0.6f * Rm), 0.15f, 1.0f) * g.reachF;
                    float vo = Vector3.Dot(vh, ow);
                    if (vo < vs) vh += ow * ((vs - vo) * Mathf.Clamp01(dtUT / 1f));
                }
                // buoyancy: slow parcels rise (big ones faster), weakens over time
                float slow = 1f - Mathf.SmoothStep(0f, 1f, sp / 25f);
                float wT = 3.2f * Mathf.Sqrt(Mathf.Max(L.r, 1f) / 12f) * Mathf.Exp(-L.age / 40f) * slow;
                vz += (wT - vz) * Mathf.Clamp01(dtUT / 1.5f);
                L.vel = vh + up * vz;
                L.pos += (L.vel + wh) * dtUT;
                // swelling: entrained air (with the distance travelled) and over time. Wedge: at the pad the parcels stay small and
                // flat, further out (where the jet blows everything) the cloud towers up - larger billows, taller than wide
                L.r = Mathf.Min(L.r + (0.28f * sp + 3.2f / (1f + L.age / 45f)) * L.growF * dtUT, Mathf.Max(L.r, CapAt(g, L, rCap, Rm)));
                float sqRest = SqRest(g, L, XN(g, L.pos, Rm));
                // while the parcel is fast, a flat layer along the ground (wall jet: grows mostly in
                // width); once it has lost most of its momentum, it rolls up - the head towers up
                // (stays rolled up, even if the late drifting apart speeds it up a little again)
                L.roll = Mathf.Max(L.roll, Mathf.Max(Mathf.SmoothStep(0f, 1f, (0.6f - sp / L.v0) / 0.35f), Mathf.SmoothStep(0f, 1f, (L.age - 1.5f) / 1.5f)));
                float sqT = Mathf.Lerp(SQFAST, sqRest, L.roll);
                L.squash += (sqT - L.squash) * Mathf.Clamp01(dtUT / (sqT > L.squash ? 0.45f : 0.2f));
                // lies on the visible ground (not below it); the fast stream also follows it downward
                float zc = Vector3.Dot(L.pos - g.centerL, up);
                Vector3 hp = L.pos - up * zc;
                float gh = GroundUnder(g, L, hp, L.r, sp, false);
                float minZ = gh + L.r * L.squash * 0.55f;
                // rise only so far that the parcel stays connected to the ground (no floating billows): the cloud
                // gets taller because the parcels swell and grow together at the head
                // the underside stays on the ground (otherwise the cloud floats): the height comes from size and tower shape
                float maxZ = minZ + L.r * L.squash * (0.1f + 0.35f * Mathf.SmoothStep(0f, 1f, (L.age - 2f) / 20f) + 0.25f * Mathf.SmoothStep(0f, 1f, (L.age - 20f) / 80f));
                if (zc < minZ) { L.pos += up * (minZ - zc); if (vz < 0f) L.vel = vh; }
                else if (zc > maxZ) { L.pos -= up * (zc - maxZ); if (vz > 0f) L.vel = vh; }
                else if (sp > 12f && zc > minZ + 0.5f) L.pos -= up * Mathf.Min(zc - minZ, 5f * dtUT);
                // thins out a little over time (grows and drifts)
                L.dens = b * Mathf.SmoothStep(0f, 1f, L.age / 0.12f) * (1f - 0.3f * Mathf.SmoothStep(0f, 1f, (L.age - 20f) / 120f));
            }

            // ----- cohesion: a calm parcel that loses contact with its nearest neighbour moves towards it
            // (the cloud stays one mass even as it spreads) -----
            if (dtUT > 0f)
                for (int i = 0; i < g.lobes.Count; i++)
                {
                    Lobe A = g.lobes[i];
                    if (A.dead || A.into != null || A.Streaming) continue;
                    Lobe nb = null; float bestEx = 1e9f;
                    for (int j = 0; j < g.lobes.Count; j++)
                    {
                        if (j == i) continue;
                        Lobe B = g.lobes[j];
                        if (B.dead || B.into != null) continue;
                        float ex = (B.pos - A.pos).magnitude - (A.r + B.r);
                        if (ex < bestEx) { bestEx = ex; nb = B; }
                    }
                    if (nb == null) continue;
                    Vector3 dv = nb.pos - A.pos;
                    float dl = dv.magnitude;
                    float gap = dl - 0.7f * (A.r + nb.r);
                    if (gap > 0f && dl > 0.01f) A.pos += dv / dl * Mathf.Min(gap, 2.5f * dtUT);
                }

            // ----- clear zone around the rocket: while it is low and the boosters burn, the jet blows the smoke aside.
            // Calm parcels that grow or drift into the clear cone around the axis are pushed out (not the fast stream
            // from the trenches - it shoots out anyway). The cone: flat, low parcels may come close to the pad
            // (smoke on the ground does not hide the rocket), tall towers stay further away. As the rocket climbs, it closes
            // within a few seconds -----
            if (dtUT > 0f)
            {
                float cT = g.feeding ? S * (1f - Mathf.SmoothStep(0f, 1f, (g.gNoz - 25f) / 50f)) : 0f;
                g.clearC = cT > g.clearC ? cT : Mathf.MoveTowards(g.clearC, cT, dtUT / 3f);
                if (g.clearC > 0.01f)
                    foreach (Lobe L in g.lobes)
                    {
                        if (L.dead || L.Streaming) continue;
                        Vector3 off = Vector3.ProjectOnPlane(L.pos - g.hitNowL, up);
                        float dl = off.magnitude;
                        float top = Vector3.Dot(L.pos - g.centerL, up) + L.r * L.squash;
                        // including warp and knobs (the visible edge reaches beyond r); this margin stays until the
                        // clear zone has closed completely (otherwise the parcels move up to the axis as the rocket climbs and hide it)
                        float need = g.clearC * (0.8f * g.rJet + 3f + 0.5f * Mathf.Max(0f, top - 2f)) + 1.25f * L.r;
                        if (dl >= need) continue;
                        Vector3 dir = dl > 0.1f ? off / dl : RotH(g, g.e1L, L.seq * 2.39996f);
                        L.pos += dir * Mathf.Min(need - dl, 25f * dtUT);
                        float vin = -Vector3.Dot(L.vel, dir);
                        if (vin > 0f) L.vel += dir * vin;
                    }
            }

            // ----- the parcels pile up at the head: a calm one that sits largely inside a bigger one merges into it -----
            int n = g.lobes.Count;
            for (int i = 0; i < n; i++)
            {
                Lobe A = g.lobes[i];
                if (A.dead || A.into != null || A.Streaming) continue;
                for (int j = 0; j < n; j++)
                {
                    if (j == i) continue;
                    Lobe B = g.lobes[j];
                    if (B.dead || B.into != null || B.Streaming || B.r > A.r) continue;
                    float lim = A.r * 0.75f - B.r * 0.15f;
                    if (lim > 0f && (B.pos - A.pos).sqrMagnitude < lim * lim) { B.into = A; g.stPile++; }
                }
            }
            // ----- limit the calm parcels (if the rocket stays on the ground, new ones keep coming) -----
            int calm = 0;
            foreach (Lobe L in g.lobes) if (!L.dead && L.into == null && !L.Streaming) calm++;
            for (int k = 0; k < 8 && calm > MAXCALM; k++) { if (!MergeRedundant(g)) break; calm--; g.stRed++; }
            for (int i = g.lobes.Count - 1; i >= 0; i--) if (g.lobes[i].dead) { g.lobes.RemoveAt(i); g.stDied++; }

            // key figures: typical parcel size (for the noise), extent (log)
            float s3 = 0f, s4 = 0f, ext = 0f;
            foreach (Lobe L in g.lobes)
            {
                float r3 = L.r * L.r * L.r;
                s3 += r3; s4 += r3 * L.r;
                ext = Mathf.Max(ext, Vector3.ProjectOnPlane(L.pos - g.centerL, up).magnitude + L.r);
            }
            float rWt = s3 > 0f ? s4 / s3 : r0;
            if (g.rW <= 0f) g.rW = rWt;
            else if (rWt > g.rW && dtUT > 0f) g.rW += (rWt - g.rW) * Mathf.Clamp01(dtUT / 4f);   // only grow, slowly: the pattern does not pump
            g.rW = Mathf.Max(g.rW, 0.33f * Rm);   // the expected billow size from the start: the heads swell at once (no smooth balloons)
            g.noiseS = 0.65f / Mathf.Max(g.rW, 2f);
            g.R = ext;
        }

        // ---------- drawing ----------
        public void Render(Transform bt, Vector3 camPos, Vector3 sunW, float time)
        {
            bodyT = bt;
            frame++;
            pFrames++;
            SetFrameConstants();
            Shader.SetGlobalFloat("_PFXTime", time);
            // flow in the jet and in the flame (frame time, smooth even without a new physics step)
            float dtR = lastRenderTime < 0f ? 0f : Mathf.Clamp(time - lastRenderTime, 0f, 0.1f);
            lastRenderTime = time;
            renderDt = dtR;
            if (dtR > 0f)
                foreach (Plume pl in plumes.Values)
                {
                    if (!pl.noiseInit) continue;
                    pl.jetPhase = Wrap50(pl.jetPhase + pl.dirL * (pl.flowSpeed * dtR * pl.jetScale));
                    pl.flamePhase = Wrap50(pl.flamePhase + pl.dirL * (pl.flameSpeed * dtR * pl.flameScaleA));
                }
            Vector3 camL = bt.InverseTransformPoint(camPos);
            camNowL = camL;
            Vector3 sunL = bt.InverseTransformDirection(sunW).normalized;
            int n = volumes.Count;
            int budget = Quality.updateBudget;
            long cellsLeft = (long)(BakeCellsPerFrame * Quality.cellScale);   // renderer v2: every rebuild bakes the grids - the optional ones share this budget
            statUpdated = 0;
            if (n > 0) rrStart = ((rrStart % n) + n) % n;
            ExpirePool();
            for (int k = 0; k < n; k++)
            {
                Volume v = volumes[(rrStart + k) % n];
                if (v.dead) continue;
                v.camDist = Mathf.Max(0f, (v.boxC - camL).magnitude - v.radiusMax);
                bool active = IsActive(v);
                bool forced = forceAll || active || frame - v.lastUpd > 100000;
                if (forced && !forceAll) statForced[v.open ? 0 : v.jet ? 1 : v.cloud != null ? 3 : 4]++;
                bool upd = forced;
                if (!upd)
                {
                    // The others: when the change since the last rebuild (at the rates measured between the last two) would
                    // show - a fraction of a screen pixel at the section's distance, a few % of density -, when the camera
                    // came much closer than the grids were baked for, and at the latest after a second (sun, fading). Between
                    // rebuilds they are drawn drifting on with the wind. Near the camera that is often (every few frames, and
                    // whatever the budget); there it used to be every frame - with burning boosters falling past the camera
                    // ~70 sections a frame (~1.7 ms) -, further away every 2-16 frames, which at 140 fps filled the budget of
                    // 40 rebuilds every frame. The round robin and the cell budget keep the baking bounded however long the
                    // trail is.
                    bool near = v.camDist < NearDist;
                    float pix = Mathf.Max(v.camDist, 1f) * pixK;
                    bool due = v.moveRate * v.sinceUT > RebuildPix * pix || v.lookRate * v.sinceUT > (near ? RebuildLookNear : RebuildLook)
                        || v.sinceDt > (near ? RebuildMaxAgeNear : RebuildMaxAge) || v.camDist < 0.6f * v.bakeDist;
                    if (due && near) { upd = true; statForced[2]++; }
                    else if (due && budget > 0 && cellsLeft > 0 && frame - v.lastUpd >= 2) { upd = true; budget--; }
                }
                if (upd)
                {
                    long ts = Now();
                    if (v.accUT > 0f || v.accDt > 0f) SimVolume(v);   // catch up on accumulated time
                    long tb = Now();
                    pSim += tb - ts;
                    if (v.dead) { v.mr.enabled = false; v.visible = false; continue; }
                    v.drawable = BuildVolume(v, sunL);
                    pBuild += Now() - tb;
                    pRebuilt++;
                    // How fast it changes, over the time since the last rebuild (merged or new: measured again): how far each
                    // billow moved past where the drawing had carried it (the drift is drawn on between rebuilds; with the
                    // shear of the wind and the rise the billows move apart) and how much it grew; how far the noise pattern
                    // zoomed at the ends (old smoke: it grows with the spreading); how much density and blends changed.
                    float disp = 0f;
                    Vector3 drifted = v.driftV * v.sinceUT, vSum = Vector3.zero;
                    for (int i = 0; i < v.pts.Count; i++)
                    {
                        Pt p = v.pts[i];
                        float rp = Radius(p, v.growth);
                        if (p.updRad >= 0f) disp = Mathf.Max(disp, (p.pos - p.updPos - drifted).magnitude + Mathf.Abs(rp - p.updRad));
                        p.updPos = p.pos; p.updRad = rp;
                        vSum += p.vel;
                    }
                    // the drift the drawing carries an old section on with (only sections that are rebuilt rarely; it moves
                    // with the mean velocity of its billows - the wind -, not with its box, which jumps when points die)
                    v.driftV = (!active && !v.open && v.cloud == null && v.pts.Count > 0) ? Vector3.ClampMagnitude(vSum / v.pts.Count, 60f) : Vector3.zero;
                    if (v.sinceUT > 0.005f && v.lastUpd > int.MinValue / 4)
                    {
                        float zoom = v.updNS > 0f ? Mathf.Abs(v.noiseScale / v.updNS - 1f) * v.radiusMax : 0f;
                        v.moveRate = (disp + zoom) / v.sinceUT;
                        v.lookRate = lookChange / v.sinceUT;
                    }
                    else if (v.lastUpd <= int.MinValue / 4) { v.moveRate = 1e9f; v.lookRate = 1e9f; }
                    v.updC = v.boxC; v.updR = v.radiusMax; v.updNS = v.noiseScale;
                    v.sinceUT = 0f; v.sinceDt = 0f;
                    v.lastUpd = frame;
                    statUpdated++;
                    if (!forced) cellsLeft -= (long)v.nx * v.ny * v.nz;   // only the optional rebuilds share the budget
                }
                v.visible = v.drawable && Visible(v, camL);
                bool mrOn = v.visible && Quality.shadows;
                if (mrOn != v.mrOn) { v.mr.enabled = mrOn; v.mrOn = mrOn; }
                v.camDist = Mathf.Max(0f, (v.boxC - camL).magnitude - v.radiusMax);
                v.nearCam = v.camDist < 1500f;
            }
            rrStart += Mathf.Max(1, Quality.updateBudget);
            RemoveDead();
        }

        // distance and horizon: if the planet lies between camera and smoke (view from orbit), do not draw
        bool Visible(Volume v, Vector3 camL)
        {
            Vector3 d = v.boxC - camL;
            float dist = d.magnitude;
            if (dist - v.radiusMax > Cfg.maxDistance) return false;
            if (camL.magnitude > bodyRadius && dist > 1f)
            {
                float t = -Vector3.Dot(camL, d) / (dist * dist);
                if (t > 0f && t < 1f && (camL + d * t).magnitude < bodyRadius * 0.999f - v.radiusMax) return false;
            }
            return true;
        }

        // the region around a flame that the shader draws (flame cone and heat glow; marchFrag's capsule): radius, and how far
        // along (x flame length, HEAT_U in PlumeFXCommon.cginc)
        const float HeatU = 1.8f;
        static float FlameReach(float r, float wI, float wX)
        {
            return Mathf.Max(r * (1.05f + (0.8f + 3.2f * wI + 1.8f * wX) * 1.25f) * 1.45f, r * (1f + (1f + 2.2f * wI + 1.8f * wX)) * 1.5f) + 0.5f;
        }

        // one point of the column chain as an element: radius, density and the shares of the noise domains
        void ColumnElem(Volume v, Pt p, Plume ow, bool virt, out float r, out float dens, out float sq, out float lw, out float jw, out float yw, out float eb, out float cs)
        {
            cs = 0f;
            if (v.jet)
            {
                // jet points: fixed shape (no swelling), density directly
                r = p.r0; dens = p.dens0; sq = 1f; lw = p.lumpW; jw = p.jetW; yw = 1f; eb = 0f;
                return;
            }
            r = Radius(p, v.growth);
            float ls = LateSpread(p.age);
            float lf = p.age / p.life;
            // the head (carried along at the jet end) has 40 %; once it stays behind it fills up within half a second (it
            // used to jump to 100 % within two frames: the column head flickered at every new point)
            float fade = Mathf.Lerp(0.4f, 1f, Mathf.SmoothStep(0f, 1f, p.age / 0.5f)) * (1f - Mathf.SmoothStep(0f, 1f, (lf - 0.55f) / 0.45f));
            // late spreading thins the smoke (the trail turns translucent before it disappears)
            dens = p.dens0 * fade * Mathf.Pow(p.r0 * ls / r, 0.6f) / Mathf.Pow(ls, 1.6f);
            dens *= Mathf.Pow(p.wide, 0.6f);                             // a wide column foot stays as dense as the ground cloud
            dens *= 1f + 0.6f * Mathf.Exp(-p.age / 2f);                 // young smoke denser: seamless with the dense jet
            if (ow != null && ow.flameI > 0f) dens *= 1f - 0.5f * ow.flameI * Mathf.Exp(-p.age / 0.6f);   // blazing jet on the ground: the smoke only forms behind it
            sq = p.squash;
            lw = 1f;
            jw = virt ? 0.25f * Mathf.Exp(-p.age / 0.6f) : 0f;          // column head: still some jet pattern
            yw = Mathf.Exp(-p.age / 4f);                                // young smoke: medium-sized eddies
            eb = 0.2f * Mathf.SmoothStep(0f, 1f, Mathf.Max((p.age - 120f) / 900f, (lf - 0.5f) / 0.5f));  // old smoke frays only slightly (stays connected)
            // style of the ground cloud (displacement instead of added bulges: large connected billows, no shreds);
            // fades in during the first second - the transition at the nozzle stays as before
            cs = Cfg.columnCloudStyle * Mathf.SmoothStep(0f, 1f, p.age / 1.2f);
        }

        void SetBox(Volume v, Vector3 mn, Vector3 mx)
        {
            v.boxC = (mn + mx) * 0.5f;
            v.boxS = Vector3.Max(mx - mn, new Vector3(0.01f, 0.01f, 0.01f));
            v.radiusMax = v.boxS.magnitude * 0.5f;
            Transform tr = v.go.transform;
            if (bodyT != null && !ReferenceEquals(v.parentT, bodyT)) { tr.SetParent(bodyT, false); v.parentT = bodyT; }
            tr.localPosition = v.boxC;
            tr.localRotation = Quaternion.identity;
            tr.localScale = v.boxS;
        }

        void AddP(Vector3 pos, float r, float d, float sq, float lw, float jw, float yw, float eb, bool link, int cut, float cs = 0f)
        {
            if (eN >= Volume.MAXP) return;
            eP[eN] = pos; eR[eN] = r; eD[eN] = d; eSq[eN] = sq; eLw[eN] = lw; eJw[eN] = jw; eYw[eN] = yw; eEb[eN] = eb; eLink[eN] = link; eLinkW[eN] = 1f; eCut[eN] = cut; eCs[eN] = cs;
            eN++;
        }

        // Assemble the points: chain of the column (+ near field at the head), booster jets, billows of the ground cloud.
        // Everything in ONE volume: one pass through the smoke, no ordering errors.
        bool BuildVolume(Volume v, Vector3 sunL)
        {
            Plume ow = v.owner;
            if (ow != null && ow.noiseInit)
            {
                v.noiseSeed = ow.noiseSeed;
                if (v.jet)
                {
                    v.noiseScale = ow.noiseScale; v.noiseK = Vector3.zero; v.noiseKY = Vector3.zero;
                    v.anchored = true; v.anchorL = ow.anchorL;
                }
                else if (v.pts.Count > 0)
                {
                    // the billows grow with the spreading smoke: enlarge the pattern about the box centre
                    // (move the reference point without a jump: the offset in noise space compensates for it)
                    float sD = ow.noiseScale / Mathf.Pow(LateSpread(v.pts[v.pts.Count / 2].age), 0.8f);
                    if (v.noiseScale <= 0f || v.boxS == Vector3.zero) v.noiseScale = sD;
                    else if (Mathf.Abs(sD - v.noiseScale) > v.noiseScale * 0.001f)
                    {
                        v.noiseK = Wrap50(v.noiseK + (v.boxC - v.anchorL) * v.noiseScale);
                        v.noiseKY = Wrap50(v.noiseKY + (v.boxC - v.anchorL) * (v.noiseScale * 2.5f));
                        v.anchorL = v.boxC;
                        v.noiseScale = sD;
                    }
                }
            }
            if (!v.anchored && v.pts.Count > 0)
            {
                v.anchored = true;
                v.anchorL = v.pts[0].pos;
                float r0s = 0f; foreach (Pt q in v.pts) r0s += q.r0;
                v.noiseScale = 1f / Mathf.Max(r0s / v.pts.Count * (1f + v.growth * 4f) * 1.3f, 1f);
            }

            eN = 0;
            lookChange = 0f;
            float rSum = 0f, rMinV = 1e9f, densMax = 0f;
            int nStat = 0;
            bool virt = v.host && ow != null && ow.column == v && ow.jetActive && v.pts.Count > 0 && ow.nVirt > 0;
            int nReal = Mathf.Min(v.pts.Count, Volume.MAXP);
            // 1. chain of the column (with its own near field: its fixed points)
            float r, dens, sq, lw, jw, yw, eb, cs;
            for (int i = 0; i < nReal; i++)
            {
                Pt p = v.pts[i];
                bool link = i < nReal - 1 || virt;
                ColumnElem(v, p, ow, virt, out r, out dens, out sq, out lw, out jw, out yw, out eb, out cs);
                // how much the look of the billow changed since the last rebuild: the spreading smoke thins out (up to ~8 %
                // per s in the first minute), the young pattern blends into the old one - a rare rebuild showed that as a step
                if (p.updRad >= 0f)
                    lookChange = Mathf.Max(lookChange, Mathf.Abs(dens - p.updDens) / Mathf.Max(Mathf.Max(dens, p.updDens), 1e-4f)
                        + Mathf.Abs(yw - p.updYw) + Mathf.Abs(eb - p.updEb) + Mathf.Abs(lw - p.updLw));
                p.updDens = dens; p.updYw = yw; p.updEb = eb; p.updLw = lw;
                rSum += r; rMinV = Mathf.Min(rMinV, r); nStat++;
                densMax = Mathf.Max(densMax, dens);
                AddP(p.pos, r, dens, sq, lw, jw, yw, eb, link, -1, cs);
            }
            int fadeIn = (v.fadeStart && nReal >= 2) ? 0 : -1;
            int fadeOut = (v.fadeEnd && !virt && nReal >= 2) ? nReal - 2 : -1;
            // light context: the smoke of the next section beyond the shared segment (and its jet, while it draws the near
            // field). The ray march does not draw it here (the crossfade is zero beyond the shared segment and the rays stop
            // there), but the light of this section sees it: otherwise the end of the section is lit through from above -
            // right after each new section the firelight of the flames showed as a bright band travelling down the column
            Volume nx = v.nextSec;
            if (fadeOut >= 0 && nx != null && !nx.dead && nx.pts.Count > 2 && eN < Volume.MAXP - 8)
            {
                bool virtN = nx.host && ow != null && ow.column == nx && ow.jetActive && ow.nVirt > 0;
                int nMore = Mathf.Min(nx.pts.Count - 2, 2);
                eLink[eN - 1] = true;
                for (int k = 0; k < nMore; k++)
                {
                    Pt p = nx.pts[2 + k];
                    ColumnElem(nx, p, ow, virtN, out r, out dens, out sq, out lw, out jw, out yw, out eb, out cs);
                    AddP(p.pos, r, dens, sq, lw, jw, yw, eb, k < nMore - 1 || (virtN && nMore == nx.pts.Count - 2), -1, cs);
                }
                if (virtN && nMore == nx.pts.Count - 2)
                    for (int j = 0; j < ow.nVirt; j++)
                    {
                        Pt q = ow.vPts[j];
                        AddP(q.pos, q.r0, q.dens0, 1f, q.lumpW, q.jetW, 1f, 0f, j < ow.nVirt - 1, -1);
                    }
            }
            // 2. near field at the column head (virtual points up to the nozzle or the confluence)
            if (virt)
            {
                for (int j = 0; j < ow.nVirt; j++)
                {
                    Pt q = ow.vPts[j];
                    AddP(q.pos, q.r0, q.dens0, 1f, q.lumpW, q.jetW, 1f, 0f, j < ow.nVirt - 1, -1);
                    densMax = Mathf.Max(densMax, q.dens0);
                }
            }
            // flat end at the nozzle (one shared jet): segments from the head to the nozzle
            if (v.host && ow != null && ow.virtCut && eN >= 2)
            {
                int noz = eN - 1;
                int from = v.jet ? 0 : Mathf.Max(nReal - 1, 0);
                for (int k = from; k < noz; k++) eCut[k] = noz;
            }
            // 3. ground cloud: smoke parcels as spheres (softly united in the shader), the fast streams from the trenches or from the
            // impact as chains (one connected jet). Room for the booster jets stays free; if it is not enough,
            // the smallest calm parcels drop first (the streams stay)
            cRh = 0f; cHc = 0f;
            if (v.cloud != null)
            {
                GroundCloud g = v.cloud;
                int reserve = (v.host && ow != null && ow.split) ? 4 * ow.nJets : 0;
                int avail = Volume.MAXP - eN - reserve;
                float ebC = 0.12f * Mathf.SmoothStep(0f, 1f, (g.age / g.life - 0.4f) / 0.6f);
                lobeSel.Clear();
                // (merging parcels deep inside their target change nothing visible: not drawn - unless a bridge of the stream
                // still ends at them, it would vanish with them)
                foreach (Lobe L in g.lobes) L.linkedFrom = false;
                foreach (Lobe L in g.lobes) if (L.linkTo != null && L.linkW > 0.02f) L.linkTo.linkedFrom = true;
                foreach (Lobe L in g.lobes)
                    if (!L.dead && L.dens >= 0.002f && (L.into == null || L.prot > -0.5f * L.r || L.linkW > 0.02f || L.linkedFrom)) lobeSel.Add(L);
                if (lobeSel.Count > avail)
                {
                    g.stDropped += lobeSel.Count - avail;
                    // only in an emergency (very many boosters): thin out the streams (every k-th by order, the ends always)
                    for (int s = 0; s < stCnt.Length; s++) { stCnt[s] = 0; stMin[s] = int.MaxValue; stMax[s] = int.MinValue; }
                    foreach (Lobe L in lobeSel)
                    {
                        if (!L.Streaming) continue;
                        int s = Mathf.Clamp(L.stream, 0, stCnt.Length - 1);
                        stCnt[s]++; stMin[s] = Mathf.Min(stMin[s], L.seq); stMax[s] = Mathf.Max(stMax[s], L.seq);
                    }
                    for (int i = lobeSel.Count - 1; i >= 0; i--)
                    {
                        Lobe L = lobeSel[i];
                        if (!L.Streaming) continue;
                        int s = Mathf.Clamp(L.stream, 0, stCnt.Length - 1);
                        int kk = Mathf.Max(1, Mathf.CeilToInt(stCnt[s] / 5f));
                        if (L.seq != stMin[s] && L.seq != stMax[s] && L.seq % kk != 0) lobeSel.RemoveAt(i);
                    }
                }
                if (lobeSel.Count > avail)
                {
                    lobeSel.Sort(delegate (Lobe x, Lobe y) { return LobePrio(y).CompareTo(LobePrio(x)); });
                    lobeSel.RemoveRange(Mathf.Max(avail, 0), lobeSel.Count - Mathf.Max(avail, 0));
                }
                // streams in the order of emission: each parcel is bridged to the one emitted after it (one connected band from the
                // exit to the head). Sorted along the path, as before, the partners changed nearly every frame (the parcels have
                // different speeds and overtake each other) and the bridges jumped. A parcel that has just left the stream stays
                // in it until its bridge has faded
                lobeSel.Sort(delegate (Lobe x, Lobe y)
                {
                    int kx = (x.Streaming || x.linkW > 0.02f || x.linkedFrom) ? x.stream : 1000, ky = (y.Streaming || y.linkW > 0.02f || y.linkedFrom) ? y.stream : 1000;
                    if (kx != ky) return kx.CompareTo(ky);
                    return x.seq.CompareTo(y.seq);
                });
                g.anyYoung = false;
                for (int k = 0; k < lobeSel.Count; k++)
                {
                    Lobe L = lobeSel[k];
                    bool link = false;
                    if ((L.Streaming || L.linkW > 0.02f) && k + 1 < lobeSel.Count)
                    {
                        Lobe N = lobeSel[k + 1];
                        float gapF = (N.pos - L.pos).magnitude / Mathf.Max(N.r + L.r, 0.1f);
                        bool near = N.stream == L.stream && (N.Streaming || N.linkW > 0.02f || N.linkedFrom) && gapF < 1.3f;   // only short bridges
                        // the bridge to the next parcel fades out over ~0.7 s when the two leave the stream, and thins as they
                        // drift apart (it used to vanish in one frame: with parcels of 100 m a large piece of the cloud jumped);
                        // a new one grows in quickly
                        float target = (L.Streaming && N.Streaming) ? 1f - Mathf.SmoothStep(0f, 1f, (gapF - 1f) / 0.3f) : 0f;
                        if (L.linkTo != N) L.linkW = 0f;
                        L.linkW = near ? Mathf.MoveTowards(L.linkW, target, renderDt / (target > L.linkW ? 0.15f : 0.7f)) : 0f;
                        L.linkTo = N;
                        link = near && L.linkW > 0.02f;
                    }
                    else { L.linkW = 0f; L.linkTo = null; }
                    // young parcels: finer knobs (the eddies only grow with the cloud) - shader: weight in the young channel
                    float yC = Mathf.Exp(-L.age / 2.5f);
                    if (yC > 0.01f) g.anyYoung = true; else yC = 0f;
                    AddP(L.pos, L.r, L.dens, L.squash, 1f, 0f, yC, ebC, link, link ? -2 : -1);
                    if (link) eLinkW[eN - 1] = L.linkW;
                    rSum += L.r; rMinV = Mathf.Min(rMinV, L.r); nStat++;
                    densMax = Mathf.Max(densMax, L.dens);
                    Vector3 dv = L.pos - g.centerL;
                    float vz = Vector3.Dot(dv, g.upL);
                    cRh = Mathf.Max(cRh, (dv - g.upL * vz).magnitude + L.r);
                    cHc = Mathf.Max(cHc, vz + L.r * L.squash);
                }
            }
            int lightCount = eN;   // light and shadow only with column and ground cloud (the narrow booster jets only cost time there)
            // 4. booster jets (one chain each from the nozzle to the confluence, flat at the nozzle)
            if (v.host && ow != null && ow.split)
            {
                for (int k = 0; k < ow.nJets && eN + 4 <= Volume.MAXP; k++)
                {
                    int b0 = eN;
                    for (int j = 0; j < 4; j++)
                    {
                        Pt q = ow.jetPts[k * 4 + j];
                        AddP(q.pos, q.r0, q.dens0, 1f, q.lumpW, q.jetW, 1f, 0f, j < 3, j < 3 ? b0 + 3 : -1);
                        densMax = Mathf.Max(densMax, q.dens0);
                    }
                }
            }
            int nf = Mathf.Min(v.flames.Count, Volume.MAXF);
            if (eN == 0 || (densMax < 0.003f && nf == 0)) return false;   // empty or practically transparent: do not draw

            // hull spheres of the elements (capsule from point i or standalone sphere) and the box
            float warpA = (v.cloud != null && cRh > 0f) ? WARP * 1.3f * v.cloud.rW : 0f;   // both stages of the displacement
            float warpRW = v.cloud != null ? v.cloud.rW : 1f;
            Vector3 mn = new Vector3(1e9f, 1e9f, 1e9f), mx = -mn;
            for (int i = 0; i < eN; i++)
            {
                bool fromPrev = i > 0 && eLink[i - 1];
                Vector3 cc; float rad;
                if (eLink[i] && i + 1 < eN)
                {
                    float ra = eR[i] * (1f + 0.5f * eLw[i]), rb = eR[i + 1] * (1f + 0.5f * eLw[i + 1]);
                    cc = (eP[i] + eP[i + 1]) * 0.5f;
                    rad = (eP[i] - eP[i + 1]).magnitude * 0.5f + Mathf.Max(ra, rb);
                    float csm = Mathf.Max(eCs[i], eCs[i + 1]);
                    if (csm > 0f) rad += 0.6f * COLWARP * Mathf.Max(eR[i], eR[i + 1]) * csm;   // column in cloud style: displacement
                    if (eCut[i] == -2)   // stream of the ground cloud: softly united and displaced like the parcels (young ones: fine knobs)
                    {
                        float rm = Mathf.Max(eR[i], eR[i + 1]);
                        rad += 0.75f * SMOOTHK * rm + 0.45f * warpA * Mathf.Min(1f, 0.4f + 0.6f * Mathf.Min(eR[i], eR[i + 1]) / Mathf.Max(warpRW, 0.1f)) + 0.15f * warpA * Mathf.Max(eYw[i], eYw[i + 1]);
                    }
                }
                else if (!fromPrev)   // sphere: edge of the soft union and displacement of the cloud (young ones: fine knobs)
                {
                    cc = eP[i];
                    rad = eR[i] * Mathf.Max(1f, eSq[i]) * (1f + 0.5f * eLw[i] * (v.cloud != null ? 0.3f : 1f) + 0.75f * SMOOTHK) + 0.45f * warpA * Mathf.Min(1f, 0.4f + 0.6f * eR[i] / Mathf.Max(warpRW, 0.1f))
                        + (v.cloud != null ? 0.15f * warpA * eYw[i] : 0f);
                }
                else { eLink[i] = false; bufD[i] = Vector4.zero; continue; }
                bufD[i] = new Vector4(cc.x, cc.y, cc.z, rad);
                Vector3 ext = new Vector3(rad, rad, rad);
                mn = Vector3.Min(mn, cc - ext); mx = Vector3.Max(mx, cc + ext);
            }
            // the flames with the glowing smoke around them, as far as the shader draws them (1.45 x the flame length, the
            // capsule radius of marchFrag): the box used to end at the flame tip - while a new section was still short, its
            // box cut off the end of the flame and the glow for a few frames (a flat edge flickering in the transition)
            for (int f = 0; f < nf; f++)
            {
                Flame fl = v.flames[f];
                float fr = FlameReach(fl.r, ow != null ? ow.flameI : 0f, ow != null ? ow.flameX : 0f);
                Vector3 fe = new Vector3(fr, fr, fr);
                Vector3 fb = fl.a + (fl.b - fl.a) * HeatU;
                mn = Vector3.Min(mn, Vector3.Min(fl.a, fb) - fe); mx = Vector3.Max(mx, Vector3.Max(fl.a, fb) + fe);
            }
            SetBox(v, mn, mx);
            Vector3 c = v.boxC;
            for (int i = 0; i < Volume.MAXP; i++)
            {
                if (i < eN)
                {
                    Vector3 q = eP[i] - c;
                    bufP[i] = new Vector4(q.x, q.y, q.z, eR[i]);
                    bufB[i] = new Vector4(eD[i], eSq[i], eLw[i], eJw[i]);
                    bufC[i] = new Vector4(eYw[i], eEb[i], eLink[i] ? Mathf.Max(eLinkW[i], 0.02f) : 0f, eCut[i]);
                    bufE[i] = new Vector4(eCs[i], 0f, 0f, 0f);
                    if (bufD[i].w > 0f) { bufD[i].x -= c.x; bufD[i].y -= c.y; bufD[i].z -= c.z; }
                }
                else { bufP[i] = new Vector4(0, 0, 0, 0.001f); bufB[i] = Vector4.zero; bufC[i] = new Vector4(0, 0, 0, -1f); bufD[i] = Vector4.zero; bufE[i] = Vector4.zero; }
            }
            if (nStat == 0) { rSum = 1f; rMinV = 1f; nStat = 1; }
            float rRefV = rSum / nStat;
            if (v.cloud != null)
            {
                // ground cloud: light sampling length from the calm typical size (the mean over the drawn elements
                // jumps when a parcel is added or merges - then the shading of the whole cloud jumped)
                rRefV = Mathf.Max(rRefV, 0.6f * v.cloud.rW);
                if (rRefV < v.cloud.rRefSm) rRefV = Mathf.Lerp(v.cloud.rRefSm, rRefV, 0.02f);
                v.cloud.rRefSm = rRefV;
                // extent: grows at once, shrinks only slowly (the transition to the column noise does not jump)
                v.cloud.extH = cRh >= v.cloud.extH ? cRh : Mathf.Lerp(v.cloud.extH, cRh, 0.02f);
                v.cloud.extV = cHc >= v.cloud.extV ? cHc : Mathf.Lerp(v.cloud.extV, cHc, 0.02f);
                cRh = v.cloud.extH; cHc = v.cloud.extV;
            }
            if (DumpHost && v.host)
            {
                DumpHost = false;
                string ds = "PLUMEFX_ELEMS vol=" + v.id + " n=" + eN + " fin=" + fadeIn + " fout=" + fadeOut;
                for (int i = 0; i < eN; i++) ds += "\n  " + i + " pos=" + (eP[i] - v.jetOriginL).magnitude.ToString("F1") + " r=" + eR[i].ToString("F1") + " d=" + eD[i].ToString("F3") + " sq=" + eSq[i].ToString("F2") + " link=" + eLink[i] + " cut=" + eCut[i] + " cs=" + eCs[i].ToString("F2") + " hull=" + bufD[i].w.ToString("F1");
                Debug.Log(ds);
            }
            long tc = Now();
            SetCommon(v, sunL, rRefV, rMinV, eN, nf, fadeIn, fadeOut, lightCount);
            long tk = Now();
            Bake(v, rRefV, rMinV);
            long te = Now();
            pCommon += tk - tc;
            pBake += te - tk;
            pBuild -= te - tc;   // build = assembling only
            return true;
        }

        // crossfade segment i -> i+1 for the ray march and the shadow (box space; w: on / radius of the column there)
        void SetSecFade(Props b, int idA, int idB, int i, bool clip)
        {
            if (i < 0 || i + 1 >= eN) { b.MarchVector(idA, Vector4.zero); b.MarchVector(idB, Vector4.zero); return; }
            Vector4 pa = bufP[i], pb = bufP[i + 1];
            // clip: the rays stop at the end of the shared segment
            b.MarchVector(idA, new Vector4(pa.x, pa.y, pa.z, clip ? 2f : 1f));
            b.MarchVector(idB, new Vector4(pb.x, pb.y, pb.z, Mathf.Max(eR[i], eR[i + 1]) * Mathf.Max(1f, Mathf.Max(eSq[i], eSq[i + 1]))));
        }

        // light, noise and box into the material block (everything relative to the box centre, axes of the celestial body)
        void SetCommon(Volume v, Vector3 sunL, float rRef, float rMinV, int nPts, int nf, int fadeIn, int fadeOut, int lightCount)
        {
            Plume ow = v.owner;
            Vector3 c = v.boxC;
            Vector3 up = c.normalized;
            float el = Vector3.Dot(up, sunL);
            float day = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.12f, 0.2f, el));
            Color warm = new Color(1f, 0.55f, 0.32f), white = new Color(1f, 0.97f, 0.92f);
            Color sc = Color.Lerp(warm, white, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-0.02f, 0.35f, el))) * (1.05f * day * Cfg.brightness);
            Color amb = new Color(0.62f, 0.68f, 0.78f) * (Mathf.Lerp(0.04f, 0.7f, day) * Cfg.brightness);
            Color bounce = new Color(0.95f, 0.92f, 0.8f) * (0.18f * Mathf.Clamp01(el) * day * Cfg.brightness);   // sunlit ground brightens the underside

            for (int g = 0; g < MaxGlows; g++) { bufG[g] = new Vector4(0, 0, 0, 0); bufG2[g] = new Vector4(0, 0, 0, 1); }
            int gi = 0;
            for (int g = 0; g < glows.Count && gi < MaxGlows; g++)
            {
                if ((glows[g].pos - c).magnitude > v.radiusMax + (glows[g].posB - glows[g].pos).magnitude + glows[g].radius * 20f) continue;
                Vector3 a = glows[g].pos - c, b2 = glows[g].posB - c;
                // by day the sunlit smoke outshines the firelight (the eye and the camera adapt to the sun): 40 %, at night all of it
                bufG[gi] = new Vector4(a.x, a.y, a.z, glows[g].strength * Mathf.Lerp(1f, 0.4f, day));
                bufG2[gi] = new Vector4(b2.x, b2.y, b2.z, glows[g].radius);
                gi++;
            }
            for (int f = 0; f < Volume.MAXF; f++)
            {
                if (f < nf)
                {
                    Flame fl = v.flames[f];
                    Vector3 fa = fl.a - c, fb = fl.b - c;
                    bufFA[f] = new Vector4(fa.x, fa.y, fa.z, fl.r);
                    bufFB[f] = new Vector4(fb.x, fb.y, fb.z, fl.bright);
                }
                else { bufFA[f] = Vector4.zero; bufFB[f] = Vector4.zero; }
            }
            float extRef = (ow != null && ow.extRef > 0f) ? ow.extRef : rRef;

            Props b = props;
            b.m = v.mat;
            // the bake: elements and what only the coarse shape and the light need
            b.BakeArray(Pid._Pts, bufP);
            b.BakeArray(Pid._PtsB, bufB);
            b.BakeArray(Pid._PtsC, bufC);
            b.BakeArray(Pid._PtsD, bufD);
            b.BakeArray(Pid._PtsE, bufE);
            float colStyle = 0f;
            for (int i = 0; i < nPts; i++) if (eCs[i] > 0.01f) { colStyle = 1f; break; }
            b.BakeFloat(Pid._ColStyle, colStyle);
            b.BakeFloat(Pid._Count, nPts);
            b.BakeFloat(Pid._LightCount, lightCount);
            // the crossfade with the neighbouring sections only when drawing (secFade in the shader): the grids keep the shared
            // segment at full density, so the light of each section sees it (no lit-through end, no bright ring)
            b.BakeFloat(Pid._FadeInSeg, -1f);
            b.BakeFloat(Pid._FadeOutSeg, -1f);
            // the rays only stop at the end of a section's last shared segment (where its light context begins): at the start
            // of the next section the flame reaches back over it
            SetSecFade(b, Pid._SecFadeInA, Pid._SecFadeInB, fadeIn, false);
            SetSecFade(b, Pid._SecFadeOutA, Pid._SecFadeOutB, fadeOut, true);
            b.BakeFloat(Pid._ShadowSteps, v.cloud != null ? Mathf.Min(Quality.shadowSteps, 3) : Quality.shadowSteps);   // large ground cloud: one step less
            b.BakeArray(Pid._Glow, bufG);
            b.BakeArray(Pid._GlowB, bufG2);
            // both: the box, the noise domains, extinction, sun direction
            b.SetVector(Pid._BoxMin, -v.boxS * 0.5f);
            b.SetVector(Pid._BoxMax, v.boxS * 0.5f);
            b.SetVector(Pid._BoxSize, v.go.transform.lossyScale);
            // (_BoxInv: set by Bake - the grids map the box onto their used part)
            b.SetVector(Pid._Up, up);
            b.SetVector(Pid._SunDir, sunL);
            b.SetFloat(Pid._Extinction, v.type.opacity * v.type.strength * Cfg.thickness / Mathf.Max(extRef, 0.5f));
            b.SetFloat(Pid._NoiseScale, v.noiseScale);
            b.SetFloat(Pid._YoungScale, v.noiseScale * 2.5f);
            b.SetVector(Pid._NoiseOrigin, v.anchorL - c);
            b.SetVector(Pid._NoiseK, v.noiseK);
            b.SetVector(Pid._NoiseKY, v.noiseKY);
            b.SetVector(Pid._NoiseOffset, v.noiseSeed);
            // ground cloud: its own coarse noise matching the size of its billows (softly blended into the column)
            if (v.cloud != null && cRh > 0f)
            {
                Vector3 cc = v.cloud.centerL - c;
                b.SetVector(Pid._CloudC, new Vector4(cc.x, cc.y, cc.z, cRh * 1.25f));   // transition to the column only outside the billows
                b.SetVector(Pid._CloudP, new Vector4(Mathf.Max(cHc, 5f) * 1.25f, v.cloud.noiseS, 1f, WARP * v.cloud.rW));
                b.SetVector(Pid._CloudK, v.cloud.noiseK);
                b.BakeFloat(Pid._CloudRW, v.cloud.rW);
                b.SetFloat(Pid._CloudYoung, v.cloud.anyYoung ? 1f : 0f);
            }
            else { b.SetVector(Pid._CloudP, new Vector4(1f, 0.01f, 0f, 0f)); b.SetFloat(Pid._CloudYoung, 0f); }
            if (ow != null)
            {
                Vector3 jo = v.jetOriginL != Vector3.zero ? v.jetOriginL : ow.emitL;
                b.SetVector(Pid._JetOrigin, jo - c);
                b.SetVector(Pid._JetPhase, ow.jetPhase);
                b.SetFloat(Pid._JetScale, ow.jetScale);
                b.MarchVector(Pid._FlPhase, ow.flamePhase);
                b.MarchVector(Pid._FlScale, new Vector4(ow.flameScaleR, ow.flameScaleA, ow.flameI, ow.flameX));
                b.MarchFloat(Pid._FlOpacity, 1f / (1f + 1.2f * ow.flameX));   // thin air: a translucent glowing plume, not a dark cone
            }
            else { b.SetVector(Pid._JetOrigin, Vector3.zero); b.SetVector(Pid._JetPhase, Vector3.zero); b.SetFloat(Pid._JetScale, 0.1f); b.MarchFloat(Pid._FlOpacity, 1f); }
            b.SetFloat(Pid._ShadowLen, Mathf.Max(rRef * 0.35f, 0.2f));
            // the march: colours, flames, the jet region
            b.MarchVector(Pid._SunColor, sc);
            b.MarchVector(Pid._AmbientColor, amb);
            b.MarchVector(Pid._BounceColor, bounce);
            b.MarchVector(Pid._SmokeColor, v.type.color);
            b.MarchFloat(Pid._FlameN, nf);
            v.heavy = nf > 0 || v.fineR > 0f;
            b.MarchFloat(Pid._FireFog, (ow != null && nf > 0) ? ow.fireFog : 0f);
            b.MarchArray(Pid._FlA, bufFA);
            b.MarchArray(Pid._FlB, bufFB);
            b.MarchVector(Pid._FineA, v.fineA - c);
            b.MarchVector(Pid._FineB, v.fineB - c);
            b.MarchFloat(Pid._FineR, v.fineR);
            b.MarchFloat(Pid._FineStep, Mathf.Max(v.fineStep, 0.02f));
        }
    }
}
