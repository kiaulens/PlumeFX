# Changelog

## Unreleased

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

## 1.0.0 (2026-10-05)

First public release.

- Volumetric, ray-marched smoke for solid rocket boosters: glowing exhaust jet from the measured nozzle exit, dense
  billowing column, long-lived trail that drifts, twists and spreads with the wind.
- Ground cloud at launch that shoots out of the flame trenches, towers up beside the rocket and keeps the rocket
  visible; it replaces KSP's own trench smoke.
- Self-shadowing, multiple scattering, sky and ground light, firelight; the smoke casts shadows.
- Offline preview renderer in the Unity project.
