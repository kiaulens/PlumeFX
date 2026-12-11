# Changelog

## 2.0.0 (2026-12-11)

The smoke has been rebuilt: it looks much closer to real launches and costs far less frame rate.

- Much faster. Liftoff with the big ground cloud: about 125 fps instead of 38 with 1.0.0 (136 without PlumeFX;
  2560x1440, RTX 5090). Long trails and boosters dropped while still burning cost much less too.
- New quality setting in the game's settings menu (Esc -> Settings -> PlumeFX): four levels from "Potato PC" to
  "NASA PC", each showing about how many fps it costs, in seven languages. Needs Harmony; without it the level is set
  in Settings.cfg.
- New look, closer to photos of Shuttle and SLS launches: a bright, boiling exhaust right out of the nozzle whose
  flickering glow lights the smoke around it, and a smooth transition into the smoke column.
- High up, in thin air, the exhaust fans out wide and turns translucent.
- Ground cloud: smoke comes out of every flame trench of the launch pad at all upgrade levels, sides without a trench
  stay clear, and the cloud moves calmly, without parts vanishing suddenly.
- No more stutter at the first ignition, no flicker between flame and column, and no jumping flame when the boosters
  burn out.
- KSP's own dust and flame-trench smoke are only switched off for the boosters PlumeFX draws; liquid engines keep
  theirs.

## 1.0.0 (2026-10-05)

First public release.

- Volumetric, ray-marched smoke for solid rocket boosters: glowing exhaust jet from the measured nozzle exit, dense
  billowing column, long-lived trail that drifts, twists and spreads with the wind.
- Ground cloud at launch that shoots out of the flame trenches, towers up beside the rocket and keeps the rocket
  visible; it replaces KSP's own trench smoke.
- Self-shadowing, multiple scattering, sky and ground light, firelight; the smoke casts shadows.
- Offline preview renderer in the Unity project.
