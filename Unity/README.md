# PlumeFX Unity project

Unity **2019.4.18f1** project (the Unity version of KSP 1.12) with:

- `Assets/Shaders/`: `PlumeFXSmoke.shader` (the ray march, one full-screen pass per volume at reduced resolution, and
  the shadow caster), `PlumeFXVoxel.compute` (bakes a volume's coarse smoke and light into 3D grids),
  `PlumeFXComposite.shader` (scene depth into the small buffer, upsampling by depth onto the image) and
  `PlumeFXCommon.cginc` (elements, noise and density, shared by shader and compute shader).
  `Assets/Editor/BuildBundles.cs` packs them into `Build/plumefx.shaders` (`build.ps1 -Shaders` in the repository root
  does that and copies the bundle into `GameData/PlumeFX/Shaders`).
- `Assets/PlumeFX/Core/PlumeCore.cs`: the smoke logic. It has no KSP references and is compiled into the plugin
  together with `Source/PlumeFX.cs`.
- `Assets/PlumeFX/Preview/PlumePreviewRunner.cs`: an offline preview that launches a rocket in a simple scene (a
  planet body, a launch pad, a sun with shadows, wind) with the real core and shader, and saves stills and video
  frames. Started from `Assets/Editor/PlumePreviewMenu.cs`. Its scene (pad, rocket, trajectory, camera views) is
  `Assets/PlumeFX/Preview/PreviewScene.cs`, shared with the viewer.
- `Assets/PlumeFX/Viewer/`: the interactive viewer (see below).

Open the project once in Unity 2019.4.18f1 (or run any batch command below) to create the `Library` folder.

## Preview

```bash
bash preview.sh                         # stills of all views at 0.5-20 s
bash preview.sh side,chase 40           # plus videos of two views, 40 s long (needs ffmpeg)
bash preview.sh "" 120 30,60,120        # stills at chosen times
```

Set `UNITY_EXE` if Unity is not in the default Hub path and `FFMPEG` if ffmpeg is not on the PATH. The preview runs
Unity in batch mode with the GPU (not `-nographics`). Output goes to `Preview/`: `shots/<view>_<t>s.png`, the contact
sheets `sheet_a.png` (0.5-5 s) and `sheet_b.png` (8-20 s), and `<view>.mp4`. `PLUMEFX_PREVIEW_DONE` in `preview.log`
reports the CPU time per frame.

Views: `side`, `chase` (like KSP's chase camera), `top`, `below`, `near` and `nozzle` (the jet close up), `high` (from the
side onto the rocket in flight: flame, jet and column head), `padclose`,
`spectator` (130 m from the pad), `front` (300 m in front of the pad, across the trenches), `behind`, `behindhigh`,
`launch`, `wide` (450 m, the whole ground cloud), `trench` (onto a trench exit), `shadow` (straight down), `far`
(7 km, the whole trail), `orbit` (85 km up).

Environment variables for the scene:

| Variable | Meaning |
|----------|---------|
| `PFX_BOOST=4` | Four boosters around a core instead of one booster. |
| `PFX_PAD=1..3` | The KSC launch pad at that level as measured in game (1: flat, no trenches; 2: 2.2 m high, trenches north, east and south; 3: 4.7 m high, trenches north and south). Default 0: a plain round pad. `PFX_TRENCH=1` is the older name for level 3. |
| `PFX_NOZD`, `PFX_THRUST` | Nozzle diameter (m) and thrust per booster (kN). |
| `PFX_ACC` | Thrust acceleration in m/s² (e.g. 11.5 for a slow launch). |
| `PFX_HOLD` | Seconds the rocket stays on the pad with engines running. |
| `PFX_BURN` | Burn time in s. |
| `PFX_SUNEL` | Sun elevation in degrees. |
| `PFX_SHOTVIEWS` | Render stills only for these views (faster). |
| `PFX_FLAMEBOOST`, `PFX_FIRE` | Override the flame settings for comparisons. |
| `PFX_DEBUG` | Shader debug modes: 1 = light without shadow, 2 = no pixel jitter, 3 = no entry search, 4 = noise source, 5 = element type (more under the viewer). |
| `PFX_TEMPORAL=0`, `PFX_TSTEP`, `PFX_TAIR`, `PFX_TWEIGHT` | Temporal accumulation off; step factors in the smoke and through air, share of each new frame. Stills reset the history and average 12 frames. |
| `PFX_LOBES=10,30`, `PFX_CLOUDLOG=1` | Log the ground cloud parcels at these times, or cloud statistics every second. |
| `PFX_GPUWIN` | GPU timing window in s (log lines `PLUMEFX_GPU`). |
| `PFX_QUALITY` | Quality level 1-4 (3 = Settings.cfg as it is). The viewer takes `-quality <n>`. |
| `PFX_RENDERALL` | A view rendered every frame as the game does (rebuilds, baking, command buffer); with it, or with a video, `PLUMEFX_PROF` lines give the main-thread cost per frame every 5 s (CPU profiling, e.g. `far` with `PFX_BURN=300 PFX_ACC=20`). |
| `PFX_SPREAD` | Distance of the four boosters from the axis in m (default 1.95). |
| `PFX_FPS` | Simulation and video frame rate (default 30; the game runs at 60-140). |
| `PFX_FLICKER`, `PFX_GLOW` | Override the settings `flicker` and `glow`. |
| `PFX_GAPS=n`, `PFX_NOHOLD=1` | Every n-th frame of the first 3 s without emission (thrust gaps); without holding the plume through them. |
| `PFX_PTLOG=1`, `PFX_VOLLOG=1`, `PFX_SECLOG=1`, `PFX_ELEMLOG=1`, `PFX_GRIDDUMP=1` | Debugging logs: new column points, the ground cloud volume per frame, the column sections at the stills, the elements of the host volume, grid A along the column head (GPU readback). |

`framediff.py <view> [from] [to]` measures the frame-to-frame change of a rendered video, which finds jumps and
popping (spikes above 3x the median). `sheet.py [times] [views]` builds a contact sheet from the stills.

The final look still needs a check in game, where Scatterer, TUFX and Deferred change light and colours.

## Viewer

An interactive version of the preview for tuning the look: the launch plays live, every value of
`GameData/PlumeFX/Settings.cfg` has a slider (changes re-simulate the launch up to the current time), a reference photo
from `References/` (repository root) shows beside or over the view, **Measure** renders the view with and without the
smoke and reports what the smoke costs per frame, **Save** writes the values back into Settings.cfg (comments and
layout stay). The scene (launch pad: plain or the KSC pad at level 1-3, one or four boosters, thrust, wind, sun) is set
in the panel.

The KSC pads come from in-game surveys of KSPTestHarness (`Scenarios/PadSurvey.cfg`, action `survey`): `Tools/pad_import.py
<survey folder> ksc_L<level>` writes `Assets/PlumeFX/Preview/Resources/PlumeFXPads/ksc_L<level>.bytes` (height field on
a 1 m grid, x east, z north, terrain at 0, and KSP's trench smoke emitters, which the preview hands to the core as the
plugin does).

```bash
"C:/Program Files/Unity/Hub/Editor/2019.4.18f1/Editor/Unity.exe" -batchmode -quit -projectPath Unity -executeMethod BuildViewer.Build -logFile Unity/build_viewer.log
```

builds `Viewer/PlumeFX Viewer.exe` (repository root, not committed); `Assets/PlumeFX/Viewer/Viewer.unity` also runs in the
editor's Play mode. Keys: Space play/pause, R restart, Tab next view, F free camera (right mouse button orbits, middle
button pans, wheel zooms), H panel. Screenshots go to `Viewer/Screenshots`. For a scripted check:
`"PlumeFX Viewer.exe" -view launch -time 8 -screenshot shot.png -measure` renders that moment, saves it and quits
(`-settings <file>` takes another Settings.cfg, `-debug <n>` a shader debug mode, `-measureSize 2560x1440` measures at
that size whatever the window is). The measurement rebuilds and bakes every volume in each timed frame and splits the
cost into bake, ray march + composite, shadow and rebuild CPU; the log line lists the grid sizes. Debug modes of the
ray march: 6 steps per pixel as colour (red: steps/256, green: lit samples/64), 7 no march at all, 8 without the
erosion noise, 9 without the light grid, 10 grid A only, 11 lean (green) or heavy (red) pass, 12 the loop without
density, 13 the set-up only, 14 without jumping over empty blocks, 15 temporal resolve (red: this frame only, green:
history), 16 lean pass only, 17 heavy pass only, 18 heavy pass without the jet grid, 19 heavy pass without the flame,
20 without the crossfade between the column sections, 22 every ray in the lean pass.
`-skipKernels <mask>` leaves out bake kernels when measuring (1 Bake, 2 Light, 4 Coarse, 8 BakeJet).
The viewer shows the smoke without KSP's post-processing (TUFX), atmosphere (Scatterer) and lighting (Deferred), so
the final colours and brightness still need a look in the game.
