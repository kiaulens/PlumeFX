# PlumeFX

Volumetric rocket smoke for Kerbal Space Program 1.12.

## Installation

1. Install [ModuleManager](https://github.com/sarbian/ModuleManager).
2. Optional: [Harmony 2](https://github.com/KSPModdingLibs/HarmonyKSP) (CKAN: Harmony2) for the quality setting in the
   game's settings menu. Without it PlumeFX works the same, and the quality level is set in a file (see Quality levels).
3. Download `PlumeFX-x.y.z.zip` from the [releases](https://github.com/kiaulens/PlumeFX/releases).
4. Copy the `GameData/PlumeFX` folder into the `GameData` folder of your KSP installation (replace an older version).

![PlumeFX: launch with ground cloud from the flame trenches](docs/plumefx.gif)

PlumeFX replaces the particle smoke of solid rocket boosters with ray-marched volumetric smoke: a glowing exhaust
jet right out of the nozzle, a dense column of billowing smoke that stays in the sky for many minutes, and at the
launch pad a ground cloud that shoots out of the flame trenches and towers up beside the rocket, as in real launches
such as the Space Shuttle's.

[![PlumeFX launch video on YouTube](docs/launch-video.jpg)](https://www.youtube.com/watch?v=Pyi7OCHruTE)

*Click the image to watch a dusk launch with PlumeFX 2.0 on YouTube.*

## Screenshots

| | |
|---|---|
| ![Liftoff](docs/shot-liftoff-close.jpg)<br>*Liftoff: the glowing exhaust lights the ground cloud* | ![Liftoff from behind the pad](docs/shot-liftoff-wide.jpg)<br>*Smoke out of the flame trenches* |
| ![8 km](docs/shot-8km.jpg)<br>*8 km* | ![25 km](docs/shot-25km.jpg)<br>*25 km: in thin air the exhaust fans out wide* |
| ![The trail over the coast](docs/shot-trail-far.jpg)<br>*The trail over the coast* | ![The trail from above](docs/shot-trail-above.jpg)<br>*The trail from above* |

## Scope and compatibility

- KSP 1.12.x on **Windows (DirectX 11)**. The shader needs shader model 5.0, and the bundle is built for Windows.
- By default only solid-fuel engines get PlumeFX smoke. On parts with a `SolidFuel` engine, a ModuleManager patch
  (`Patches/BoosterFX.cfg`) removes all stock and ReStock particle effects (flame, smoke, sparks), because PlumeFX
  draws both flame and smoke there. Sounds stay. Liquid engines keep their stock or Waterfall effects.
- Tested with stock and ReStock boosters, Scatterer, EVE, TUFX, Deferred, Parallax and Waterfall.
- If [ChuteFX](https://github.com/kiaulens/ChuteFX) is installed, both mods share the same wind.

## Features

**Exhaust jet**
- A glowing fire jet starts in the nozzle exit plane, which PlumeFX measures from the part geometry. Near the ground
  it is long and blazing; with altitude it gets shorter, and in vacuum only a short core remains.
- Right behind the nozzle the smoke is a dense, boiling fog that glows white-hot, then yellow and orange, before it
  turns into white smoke. Several boosters each get their own jet, and the jets merge into one column.

**Smoke column and trail**
- The column builds from the rocket's real path, sticks to the air, drifts with the wind, and twists over the
  minutes because the wind turns with altitude.
- A slow rocket leaves more smoke per metre, so the column is thick at liftoff. Shortly after liftoff its foot swells
  wide and fills the space between the banks of the ground cloud.
- In thin air the exhaust fans out wide and turns translucent, and the smoke fades out softly; above about 30 km on
  Kerbin only the glowing exhaust is left.
- The trail stays up to 25 minutes of game time, spreads, thins out and frays, and you can still see it as a line
  from orbit.

**Ground cloud**
- While the jet hits the ground, smoke parcels shoot out with the jet's pressure. At the KSC pad they come out of the
  flame trenches as a flat, fast layer along the ground, then roll up into cauliflower towers at the head. The cloud
  grows by adding new parts, not by scaling up.
- It follows the pad's upgrade level: level 1 has no flame trenches (the cloud spreads all around), level 2 has
  trenches to the north, east and south, level 3 to the north and south; sides without a trench get no smoke. The
  trench exits come from KSP's own pad, so other launch sites with trenches work the same way.
- It forms a wedge: low near the pad, with tall towers further out. One trench side gets more smoke than the others,
  at random for each launch.
- The rocket stays visible: while it is low and the boosters burn, the jet keeps a clear zone around it.
- After liftoff the cloud keeps growing for minutes, drifts with the surface wind and slowly thins out.
- On the solid boosters, KSP's own ground effect (dust where the jet hits the ground, smoke from the flame trenches) is
  switched off, and the ground cloud takes its place. Liquid engines keep theirs, also on the same rocket.

**Rendering**
- The smoke is lit by the sun with self-shadowing, multiple scattering, sky light and light bounced off the ground.
  The flame glows on the smoke around it.
- The smoke casts shadows on the ground and on vessels, and terrain and buildings hide it correctly.
- Column, jets and ground cloud that overlap are drawn as one volume, so there are no sorting errors between them.
- Each volume's coarse smoke and its light are baked into 3D grids on the GPU (compute shader) whenever it changes; the
  ray march samples them and adds the fine structure from noise per sample. Only the narrow jet at the nozzle and the
  flame are still computed from their shapes. The smoke is drawn at reduced resolution (set by the quality level),
  refined over several frames and upsampled along the depth of the scene, so it stays in front of and behind the
  rocket, the tower and the terrain where it should.

## Quality levels

![The PlumeFX section in the game's settings window](docs/settings-menu.png)

In flight press **Esc**, choose **Settings** and scroll down to **PlumeFX**. Set the **Smoke quality** slider and click
**Apply** or **Accept**: the smoke changes at once, and the level is kept on this PC for all saves. This needs
[Harmony 2](https://github.com/KSPModdingLibs/HarmonyKSP); without it set `quality = 1` to `4` in
`GameData/PlumeFX/Settings.cfg`.

| Level | What it is for | Costs up to about* |
|-------|----------------|--------------------|
| 1 Potato PC | Your launch stutters already: smoke that won't make it worse | 5 % fps |
| 2 Frugal | A little plainer than the default, hardly any fps lost | 7 % fps |
| 3 Default (recommended) | A normal PC, and it should look good | 10 % fps |
| 4 NASA PC | Your launch doesn't stutter at all: the best looks | 15 % fps |

\* Fps lost in KSP at 2560x1440 on an RTX 5090 (stock Learstar A1: liftoff, climb, wide view of the launch) against
the same flight without PlumeFX. On a slower graphics card the smoke costs a larger share; on a PC limited by the
main thread (many mods, many planets) much less of it shows.

## Settings

All settings are in `GameData/PlumeFX/Settings.cfg` and are read when the game starts. Each one is commented.
The ones you are most likely to change:

| Setting | Default | Meaning |
|---------|---------|---------|
| `groundCloud` | `true` | Ground cloud at launch. `false`: the smoke only lies flat on the ground at liftoff. |
| `groundSize` | `1.0` | Size of the ground cloud. It grows with thrust anyway. |
| `groundDrift`, `windDrift` | `0.7`, `0.3` | How strongly the ground cloud and the column drift with the wind. |
| `trailLife` | `1500` | Seconds of game time the trail stays at most. |
| `fire`, `flameBoost`, `fireBoost` | `3`, `14`, `1.4` | Brightness of the exhaust and the extra length and brightness of the flame near the ground. |
| `flicker`, `crevice` | `0.4`, `0.3` | Flicker of the firelight with the boiling exhaust; darker crevices between the small lumps of the smoke. |
| `columnCloudStyle` | `1` | Column with large connected billows like the ground cloud. `0` gives finer, more ragged billows. |
| `shadows` | `true` | The smoke casts shadows. |
| `resolution` | `0.5` | Fraction of the screen resolution (per axis) the smoke is computed at. `1` is sharper and costs about three times as much. |
| `temporal` | `true` | Each frame samples the smoke more coarsely, offset from frame to frame, and the last frames are averaged (following the camera). Much cheaper; `false` computes every frame completely. |
| `steps`, `shadowSteps` | `64`, `4` | Ray-marching quality. |
| `maxVolumes`, `maxDistance` | `0`, `600000` | Limits on smoke sections (`0` = unlimited) and draw distance in m. |
| `srbStrength`, `keroloxStrength`, `methaloxStrength`, `hydrogenStrength` | `1`, `0`, `0`, `0` | Smoke per propellant type. Only solid fuel is tuned; the others are experimental. |
| `debugLog` | `false` | More messages tagged `[PlumeFX]` in `KSP.log` (a status line every second, engines, plumes), for tracking down problems. A few lines (start, errors) are always written. |

## Performance

PlumeFX is a ray marcher, so it costs GPU time, mostly while a large ground cloud fills the screen. Measured in KSP at
2560x1440 with the stock Learstar A1 (four Kickbacks) on an RTX 5090, against the same flight without PlumeFX: liftoff
with the cloud filling the view 126 against 136 fps (-8 %, about 0.6 ms per frame), the climb 134 against 145 fps,
the wide view of the launch 120 against 127 fps, the ascent with a long trail 161 against 177 fps and 10 km about 174
against 187 fps. The main thread spends about 0.2-0.3 ms per frame on the smoke of one launch, and with very many trail
sections (the x5 booster dropping four boosters while they burn: up to 400) 0.7 ms while they burn and 0.25 ms after.
Trail sections are recomputed only when their change would show on the screen (and drawn drifting with the wind in
between), the baking is limited per frame, and smoke behind the planet's horizon is not drawn. If your frame rate
drops, choose a lower quality level (see Quality levels).

## Building

```powershell
./build.ps1 -KspPath "C:\Path\To\Kerbal Space Program"                 # builds GameData/PlumeFX/Plugins/PlumeFX.dll
./build.ps1 -KspPath "C:\Path\To\Kerbal Space Program" -Shaders        # ... and rebuilds the shader bundle with Unity
./build.ps1 -KspPath "C:\Path\To\Kerbal Space Program" -Deploy         # ... and copies GameData/PlumeFX into KSP
./build.ps1 -KspPath "C:\Path\To\Kerbal Space Program" -Package        # ... and creates the release zip
```

The plugin is C# 5, compiled with the .NET Framework compiler that ships with Windows. It is built from
`Source/PlumeFX.cs` (the KSP side: settings, engines, ground, wind, sun), `Source/SettingsUI.cs` (the entry in the
game's settings menu; compiled against Harmony, `GameData/000_Harmony/0Harmony.dll` of the KSP you build with, but
optional at runtime) and `Unity/Assets/PlumeFX/Core/PlumeCore.cs` (the smoke logic, shared with the preview). The shader bundle in `GameData/PlumeFX/Shaders` is committed, so you only
need Unity **2019.4.18f1** (KSP's version) when you change the shader. Set `KSP_PATH` and `UNITY_EXE` instead of the
parameters if you like. KSP locks the DLL while it is running, so close the game before deploying.

## Offline preview

`Unity/` is a Unity 2019.4.18f1 project that simulates a launch with the real core and shader and renders stills and
videos from several cameras, which is much faster than testing in game. See [Unity/README.md](Unity/README.md).

![Offline preview: four boosters at the pad and in flight](docs/preview.png)

*Offline preview renderer (plain Unity scene, no KSP lighting). In game, Scatterer and TUFX add atmosphere and bloom.*

## License

[MIT](LICENSE)
