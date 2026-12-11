# Changelog

## Unreleased

- Less CPU time with many smoke sections (long trails, burning boosters dropped near the camera): old sections are
  rebuilt when their change would show on the screen (a third of a pixel, a few % of density) instead of every 2-16
  frames, and drawn drifting on with the wind in between; sections near the camera no longer every frame (only the
  youngest and the one behind the plume's head); grids are reused instead of reallocated (a growing head section got
  new 3D textures almost every frame); the draw computes the boxes from the body instead of asking each section's
  transform. Measured in KSP (2560x1440, RTX 5090) with the x5 booster dropping four burning boosters, up to 400
  sections: PlumeFX's main-thread time per frame 0.7 instead of 2.4 ms while they burn and 0.25 instead of 1.1 ms after,
  118 -> 170 and 157 -> 186 fps. The look is unchanged (stills, frame-to-frame change of the trail as smooth as before).

- Quality levels: a slider in the game's settings menu (Esc -> Settings -> PlumeFX; with Harmony 2, optional) with four
  levels from "Potato PC" to "NASA PC", each with what it costs, in seven languages. It applies at once and is kept per
  PC in `PluginData/PlumeFX.cfg` (or `quality` in Settings.cfg). Measured at 2560x1440 on an RTX 5090: about 4-5 %,
  6-7 %, 8-9 % (default) and 10-14 % fewer fps. The cheaper levels also bound the longest rays (steps per ray, stop in
  dense smoke, coarser steps through jet and flame), which is where the time goes.

- Ground cloud: every flame trench of the pad is used (up to four). The KSC pad at level 2 has trenches to the north,
  east and south; before, only two of them got smoke. Level 1 (no trenches) and level 3 (north and south) as before.
- KSP's own ground effect (dust where the jet hits the ground, smoke from the flame trenches) is now switched off only
  for the solid boosters PlumeFX draws. Before, the trench smoke was off at every launch, also for rockets without
  boosters, while the boosters still raised KSP's dust next to the ground cloud. Liquid engines keep both effects.
  The setting `stockPadSmoke` is now called `stockSurfaceFX`; the old name still works.
- Ground cloud: on a pad with flame trenches the smoke that flows over the pad only goes out to the trench sides.
  Before, a part of it also went to the closed sides, e.g. onto the ramp west of the KSC pad at level 2 and 3.
- Preview and viewer: the KSC launch pad at levels 1-3 as measured in game (height field and trench exits),
  selectable in the viewer; `PFX_PAD=1..3` for the batch preview.
- New renderer, much faster: each smoke volume's coarse density and light are baked into 3D grids by a compute shader
  when it changes, and the ray march samples them instead of evaluating every billow and shadow ray per sample. The
  smoke is drawn at half resolution (new setting `resolution`) and upsampled along the scene depth. The ray march jumps
  over empty blocks, the firelight is baked with the light, and only rays that pass a flame or the jet at the nozzle
  run the exact (heavy) code. In KSP at 2560x1440 a Learstar A1 liftoff went from 38 to about 107 fps (134 fps without
  PlumeFX), the climb from 59 to 119 (143). The look stays the same apart from slightly softer edges.
- Renderer: temporal accumulation (new setting `temporal`, on by default). Each frame samples the smoke with larger
  steps, offset from frame to frame, and the last frames are averaged along the camera's motion (with the depth of the
  smoke, so the history follows it; it is dropped where something hid that spot before and for the flames). The
  narrow jet at the nozzle now has a fine grid of its own instead of evaluating every element per step: that was most
  of the remaining cost. Faster baking (the occupancy grid in parallel, no light far outside the smoke), each uniform
  set only where it is read. At 2560x1440 with a Learstar A1: liftoff 126 fps against 136 without PlumeFX (was 107),
  climb 134 against 145 (was 119), the ascent with a long trail 161 against 177. A side effect: the faint ring lines
  inside the cloud are gone.
- The shaders are compiled while the flight scene loads (the first ignition after an update no longer stutters for
  about 0.2 s).
- Look, first pass towards the launch photos: the exhaust at the nozzle is lumpy from the exit plane on, with a finer
  pattern that churns (two noise layers drift and fade in turns) while it streams away; the flame and the glowing
  exhaust consist of hot and cooler cells instead of smooth streaks, and near the ground the exhaust stays dense enough
  to show them. The firelight flickers with the boiling exhaust (new setting `flicker`) and reaches further into the
  smoke; the exhaust is no longer lit flat white by its own flame. The crevices between the small lumps are a little
  darker (new setting `crevice`), so the cauliflower surface of the ground cloud stands out.
- Fix: a short gap in an engine's thrust (a frame or two, e.g. while the launch clamps let go, with mods that handle
  the engines such as PersistentThrust) ended the plume, and the next frame started a new one with a new column and
  ground cloud on top of the old ones: a huge cloud around the rocket right after liftoff. Plumes are now held through
  gaps of up to 0.25 s.
- The jet and the flame start a little inside the nozzle: there was a visible gap below the nozzle (the flame faded in
  over 2.5 % of its length, over a metre for big boosters). The jet is wider, denser and lumpier at the nozzle.
- Firelight: up to eight light sources per smoke volume (with four boosters the light at the jet's impact on the ground
  was the fifth and fell away, so the launch cloud was not lit by the jet), inverse-square falloff with the smoke's
  shadow (the faces towards the flame glow, the far side much less), stronger and warmer at the impact.
- The glowing smoke around the flame fades out gradually beyond the flame tip instead of ending at an edge; the ground
  cloud has a third, finer octave of billows.
- Transition from the jet into the column: the flame widens as a cone and runs out into the column head instead of
  ending in a candle-like tip, its colour goes from white-hot over yellow to orange towards the end, the smoke around
  the jets widens steadily up to the column, and the firelight reaches to the flame tip: flame, glowing smoke and lit
  smoke now run into each other.
- Fix: the firelight of the previous change tinted the whole ground cloud orange in daylight (strongly with TUFX). By
  day it is now weaker (the sunlit smoke outshines it), at night full; it hardly gets through the smoke any more.
- Fix: grain in thin smoke right around the camera (e.g. the camera inside the column or the cloud). The temporal
  history was reprojected through the planet's transform in single precision, which near the camera moved it by
  pixels; now composed in double precision. The offsets of the samples follow a golden-ratio sequence per pixel.
- Fix: the transition from the flame into the column flickered briefly now and then (each time the column started a
  new section, every few seconds after liftoff). The new section shared only one frame of motion with the old one, so
  the glow of the jet ended in a hard cut; the light of the old section saw its own end lit through (at night a bright
  ring that travelled down the column); the first frame of a new section was baked far too coarsely; and its box cut
  off the end of the flame for a few frames. Now the sections share a whole segment, cross-fade only when drawn (the
  light sees the full smoke and the start of the next section), and the flame region is always inside the box.
- Ground cloud calmer: a billow that merges into a neighbour now sinks into it over seconds instead of vanishing within
  a second, its shape adapts slowly, and more billows may exist at once. The bridges along the fast streams fade out
  instead of disappearing in one frame and no longer jump between neighbours.
- The orange zone behind the flame reaches further into the smoke (the glow of the hot exhaust and the firelight).
- In thin air the flame opens wider and gets longer (the exhaust expands), and the column starts narrower and widens
  behind it like a cone. Before, high up narrow flames sat on a much wider, blunt column.
- An engine that loses thrust for a frame or two at high speed no longer makes its flame jump back for that frame.
  The log sums these gaps up instead of one line per gap.
- The exhaust right behind the nozzle more like the SLS boosters: the glowing sheath is a little wider than the nozzle,
  widens faster in the first metres, is denser and lumpier, and its colour is cream rather than saturated yellow; the
  plumes of several boosters merge into one bright mass sooner.
- Fix: high up the exhaust turned into a dark brown cone. The expanded flame got wider and dimmer but kept its full
  opacity, so it hid more light than it gave. Now it gets translucent as it expands, stays hotter (white-yellow) and
  smooth along the whole fan, like the boosters' plumes in photos at 40-50 km.
- Fix: at the boosters' burnout the flame ran up past the rocket for a moment. While the thrust came and went every
  other frame, the rocket's speed was measured twice too high, and the held flame was carried ahead at that speed.
  Held frames now follow the rocket's actual flight path (along its axis they drifted sideways in a gravity turn), also
  at orbital speeds (the measured speed was capped at 3000 m/s: at 3600 m/s the flame fell behind).
- The translucent exhaust high up no longer looks grainy: it is sampled as finely as an opaque one, and its pattern
  gets smoother the more it expands.

## 1.0.0 (2026-10-05)

First public release.

- Volumetric, ray-marched smoke for solid rocket boosters: glowing exhaust jet from the measured nozzle exit, dense
  billowing column, long-lived trail that drifts, twists and spreads with the wind.
- Ground cloud at launch that shoots out of the flame trenches, towers up beside the rocket and keeps the rocket
  visible; it replaces KSP's own trench smoke.
- Self-shadowing, multiple scattering, sky and ground light, firelight; the smoke casts shadows.
- Offline preview renderer in the Unity project.
